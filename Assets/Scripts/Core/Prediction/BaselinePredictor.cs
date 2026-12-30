// BaselinePredictors.cs
// Baselines for the rollback prediction experiments: plain n-gram (Markov chain) models of a player's raw input
// stream, with no game situation and no facing. They show how much of the profile predictor's gain comes from
// the player's input history alone, and how much from the extra context (how long the input has been held, the
// fighter's situation).
//
//   MARKOV1     next input given the current input
//   MARKOV2     next input given the last two frames' inputs
//   MARKOV+RUN  next input given the current input and how long it has been held (no situation)
//
// Trained on the same matches as the PLAYER profile, and like it they keep learning from the inputs received
// during the match (weight MatchWeight). The guess is a rollout from the last received frame, taking the most
// likely next input each frame; with no data for a context (or a tie with holding) they hold the input, which
// is STANDARD.

using System;
using System.Collections.Generic;

namespace DFIR.Core.Prediction
{
    public enum MarkovContext
    {
        Order1, 
        Order2,
        Run,
    }

    public sealed class MarkovPredictor : IInputPredictor
    {
        readonly MarkovContext context;
        readonly Dictionary<ulong, InputProfile.Node> counts = new Dictionary<ulong, InputProfile.Node>();
        readonly Dictionary<ulong, InputProfile.Node> trained;
        readonly bool adapt; 
        readonly int matchWeight;

        int learnedTo = -1, lPrev, lCur, lRun;
        const int LearnWindow = 128;
        public string Name { get; }

        public MarkovPredictor(MarkovContext context, IEnumerable<ushort[]> streams, bool adapt = true, int matchWeight = 4)
        {
            this.context = context;
            this.adapt = adapt;
            this.matchWeight = matchWeight;
            Name = context == MarkovContext.Order1 ? "MARKOV1" : context == MarkovContext.Order2 ? "MARKOV2" : "MARKOV+RUN";
            if (streams != null)
            {
                foreach (var s in streams)
                {
                    if (s == null || s.Length < 2) continue;
                    int prev = InputProfile.NoSymbol, cur = InputProfile.Symbol(s[0]), run = 1;
                    for (int f = 1; f < s.Length; f++)
                    {
                        int next = InputProfile.Symbol(s[f]);
                        Count(counts, prev, cur, run, next, 1);
                        Step(ref prev, ref cur, ref run, next);
                    }
                }
            }
            trained = new Dictionary<ulong, InputProfile.Node>(counts.Count);
            foreach (var kv in counts) trained[kv.Key] = Copy(kv.Value);
        }

        static InputProfile.Node Copy(InputProfile.Node node)
        {
            var c = new InputProfile.Node();
            for (int i = 0; i < node.Count; i++) c.Add(node.Symbols[i], node.Counts[i]);
            return c;
        }

        public void BeginMatch()
        {
            counts.Clear();
            foreach (var kv in trained) counts[kv.Key] = Copy(kv.Value);
            learnedTo = -1;
        }

        void Step(ref int prev, ref int cur, ref int run, int next)
        {
            if (context == MarkovContext.Order2) { prev = cur; run = next == cur ? Math.Min(run + 1, InputProfile.MaxRun) : 1; cur = next; }
            else InputProfile.Advance(ref prev, ref cur, ref run, next);
        }

        ulong Key(int level, int prev, int cur, int run)
        {
            if (level == 0 || context == MarkovContext.Order1) return (ulong)cur;
            if (context == MarkovContext.Order2) return (1UL << 40) | ((ulong)prev << 16) | (ulong)cur;
            return (2UL << 40) | ((ulong)InputProfile.RunBucket(run) << 16) | (ulong)cur;
        }

        void Count(Dictionary<ulong, InputProfile.Node> dict, int prev, int cur, int run, int next, int n)
        {
            for (int level = 0; level < 2; level++)
            {
                if (level == 1 && context == MarkovContext.Order1) break;
                ulong k = Key(level, prev, cur, run);
                if (!dict.TryGetValue(k, out var node)) dict[k] = node = new InputProfile.Node();
                node.Add(next, n);
            }
        }

        int Best(int prev, int cur, int run)
        {
            for (int level = context == MarkovContext.Order1 ? 0 : 1; level >= 0; level--)
            {
                if(!counts.TryGetValue(Key(level, prev, cur, run), out var node) || node.Total == 0) continue;
                int best = cur, bestCount = node.CountOf(cur);
                for (int i = 0; i < node.Count; i++)
                {
                    int sym = node.Symbols[i]; int cnt = node.Counts[i];
                    if (cnt > bestCount || (cnt == bestCount && best != cur && sym < best)) { best = sym; bestCount = cnt; }
                }
                return best;
            }
            return cur;
        }

        void Learn(IRemoteHistory history)
        {
            int last = history.LastConfirmed;
            if (last < 1) return;
            if (learnedTo < 0 || last - learnedTo > LearnWindow)
            {
                int start = Math.Max(0, last - LearnWindow);
                lPrev = InputProfile.NoSymbol; lCur = InputProfile.Symbol(history.Confirmed(start)); lRun = 1;
                learnedTo = start;
            }
            for (int f = learnedTo + 1; f <= last; f++)
            {
                int next = InputProfile.Symbol(history.Confirmed(f));
                Count(counts, lPrev, lCur, lRun, next, matchWeight);
                Step(ref lPrev, ref lCur, ref lRun, next);
            }
            learnedTo = last;
        }

        public ushort Predict(IRemoteHistory history, int frame)
        {
            int k = history.LastConfirmed;
            if (k < 0) return 0;
            if (adapt) Learn(history);
            int prev, cur, run;
            if(adapt && learnedTo == k) { prev = lPrev; cur = lCur; run = lRun; }
            else
            {
                cur = InputProfile.Symbol(history.Confirmed(k));
                prev = context == MarkovContext.Order2 ? (k > 0 ? InputProfile.Symbol(history.Confirmed(k - 1)) : InputProfile.NoSymbol) : InputProfile.NoSymbol;
                run = 1;
                if (context == MarkovContext.Run)
                    for (int f = k - 1; f >= 0 && f > k - InputProfile.MaxRun && InputProfile.Symbol(history.Confirmed(f)) == cur; f--) run++;
            }
            for (int f = k + 1; f <= frame; f++)
            {
                int next = Best(prev, cur, run);
                Step(ref prev, ref cur, ref run, next);
            }
            return (ushort)cur;
        }
    }
}