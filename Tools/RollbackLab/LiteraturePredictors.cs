// LiteraturePredictors.cs


using System;
using System.Collections.Generic;
using System.Linq;
using DFIR.Core.Prediction;

namespace DFIR.RollbackLab
{
    sealed class GuessLedger
    {
        const int Ring = 1024;
        readonly int[] frame = new int[Ring];
        readonly ushort[] guess = new ushort[Ring];
        int settled = -1;

        public GuessLedger() { Reset(); }
        public void Reset() { for (int i = 0; i < Ring; i++) frame[i] = -1; settled = -1; }

        public void Record(int f, ushort g) { frame[f % Ring] = f; guess[f % Ring] = g; }

        public void Settle(IRemoteHistory h, Action<int, ushort, ushort> settle)
        {
            int k = h.LastConfirmed;
            if (settled < k - Ring + 1) settled = k - Ring + 1;
            for (int f = settled + 1; f <= k; f++)
            {
                int slot = f % Ring;
                if (frame[slot] == f) { settle(f, guess[slot], (ushort)InputProfile.Symbol(h.Confirmed(f))); frame[slot] = -1; }
            }
            if (k > settled) settled = k;
        }
    }

    sealed class HybridPredictor : IInputPredictor
    {
        readonly IInputPredictor inner;
        readonly StandardPredictor standard = new StandardPredictor();
        readonly GuessLedger innerLedger = new GuessLedger(), stdLedger = new GuessLedger();
        readonly int window;
        readonly Queue<(bool inner, bool std)> recent = new Queue<(bool, bool)>();
        int innerWrong, stdWrong;
        public long FramesOnStandard;

        public string Name { get; }
        public HybridPredictor(IInputPredictor inner, string name, int window = 600) { this.inner = inner; Name = name; this.window = window; }

        public void BeginMatch()
        {
            inner.BeginMatch();
            innerLedger.Reset(); stdLedger.Reset(); recent.Clear(); innerWrong = stdWrong = 0;
        }

        readonly Dictionary<int, bool> settledStd = new Dictionary<int, bool>();
        Action<int, ushort, ushort> settleStd, settleInner;

        void SettleInner(int f, ushort g, ushort t)
        {
            if (!settledStd.TryGetValue(f, out bool sw)) return;
            bool iw = g != t;
            recent.Enqueue((iw, sw));
            if (iw) innerWrong++;
            if (sw) stdWrong++;
            if (recent.Count > window) { var o = recent.Dequeue(); if (o.inner) innerWrong--; if (o.std) stdWrong--; }
        }

        public ushort Predict(IRemoteHistory h, int frame)
        {
            settledStd.Clear();
            stdLedger.Settle(h, settleStd ??= (f, g, t) => settledStd[f] = g != t);
            innerLedger.Settle(h, settleInner ??= SettleInner);
            ushort gi = inner.Predict(h, frame), gs = standard.Predict(h, frame);
            innerLedger.Record(frame, gi); stdLedger.Record(frame, gs);
            if (innerWrong > stdWrong) { FramesOnStandard++; return gs; }
            return gi;
        }
    }

    sealed class HedgePredictor : IInputPredictor
    {
        readonly IInputPredictor[] experts;
        readonly GuessLedger[] ledgers;
        readonly double[] w;
        readonly double eta, share;
        readonly ushort[] guesses;
        public string Name { get; }

        public readonly long[] Leading;

        public HedgePredictor(string name, IInputPredictor[] experts, double eta = 0.3, double share = 0.002)
        {
            Name = name; this.experts = experts; this.eta = eta; this.share = share;
            ledgers = experts.Select(_ => new GuessLedger()).ToArray();
            w = new double[experts.Length]; guesses = new ushort[experts.Length]; Leading = new long[experts.Length];
            settle = new Action<int, ushort, ushort>[experts.Length];
            for (int i = 0; i < experts.Length; i++)
            {
                int e = i;
                settle[i] = (f, g, t) =>
                {
                    if (!losses.TryGetValue(f, out var l))
                    {
                        l = spare.Count > 0 ? spare.Pop() : new int[experts.Length];
                        Array.Clear(l, 0, l.Length);
                        losses[f] = l;
                    }
                    if (g != t) l[e] = 1;
                };
            }
        }

        readonly Action<int, ushort, ushort>[] settle;
        readonly Dictionary<int, int[]> losses = new Dictionary<int, int[]>();
        readonly Stack<int[]> spare = new Stack<int[]>();

        public void BeginMatch()
        {
            foreach (var e in experts) e.BeginMatch();
            foreach (var l in ledgers) l.Reset();
            for (int i = 0; i < w.Length; i++) w[i] = 1.0 / w.Length;
        }

        public ushort Predict(IRemoteHistory h, int frame)
        {
            for (int i = 0; i < experts.Length; i++) ledgers[i].Settle(h, settle[i]);
            foreach (var l in losses.Values)
            {
                spare.Push(l);
                double sum = 0;
                for (int i = 0; i < w.Length; i++) { w[i] *= Math.Exp(-eta * l[i]); sum += w[i]; }
                for (int i = 0; i < w.Length; i++) w[i] = (1 - share) * (w[i] / sum) + share / w.Length;
            }
            losses.Clear();
            int lead = 0;
            for (int i = 0; i < experts.Length; i++)
            {
                guesses[i] = experts[i].Predict(h, frame);
                ledgers[i].Record(frame, guesses[i]);
                if (w[i] > w[lead]) lead = i;
            }
            Leading[lead]++;
            ushort best = guesses[0];
            double bestScore = Score(best);
            for (int i = 1; i < experts.Length; i++)
            {
                double s = Score(guesses[i]);
                if (s > bestScore + 1e-12) { best = guesses[i]; bestScore = s; }
            }
            return best;
        }

        double Score(ushort guess)
        {
            double s = 0;
            for (int i = 0; i < guesses.Length; i++) if (guesses[i] == guess) s += w[i];
            return s;
        }
    }

    sealed class KnnIndex
    {
        public sealed class Context { public int Sit, Prev, Cur, Run; public Dictionary<int, int> Next = new Dictionary<int, int>(); public int Total; }
        public readonly Dictionary<int, List<Context>> byCurrent = new Dictionary<int, List<Context>>();
        public readonly System.Collections.Concurrent.ConcurrentDictionary<long, int> memo = new System.Collections.Concurrent.ConcurrentDictionary<long, int>();
        public readonly int k;

        public KnnIndex(IEnumerable<(ushort[] inputs, ushort[] situations, int frames)> streams, int k = 20)
        {
            this.k = k;
            var index = new Dictionary<long, Context>();
            foreach (var (inputs, sits, frames) in streams)
            {
                int prev = InputProfile.NoSymbol, cur = Situation.Relative(InputProfile.Symbol(inputs[0]), sits[0]), run = 1;
                for (int f = 1; f < frames; f++)
                {
                    int next = Situation.Relative(InputProfile.Symbol(inputs[f]), sits[f]);
                    int sit = sits[f] & 127, rb = InputProfile.RunBucket(run);
                    long key = ((long)sit << 32) | ((long)prev << 20) | ((long)cur << 8) | (long)rb;
                    if (!index.TryGetValue(key, out var c))
                    {
                        index[key] = c = new Context { Sit = sit, Prev = prev, Cur = cur, Run = run };
                        if (!byCurrent.TryGetValue(cur, out var list)) byCurrent[cur] = list = new List<Context>();
                        list.Add(c);
                    }
                    c.Next.TryGetValue(next, out int n); c.Next[next] = n + 1; c.Total++;
                    InputProfile.Advance(ref prev, ref cur, ref run, next);
                }
            }
        }
    }

    sealed class KnnPredictor : IInputPredictor
    {
        readonly KnnIndex index;

        int cacheK = -1, cacheTo;
        int cPrev, cCur, cRun;
        readonly List<ushort> cached = new List<ushort>();
        public string Name { get; }

        public KnnPredictor(string name, KnnIndex index) { Name = name; this.index = index; }

        public void BeginMatch() { cacheK = -1; }

        static void Parts(int code, out int action, out int ready, out int dist, out int att)
        {
            if (Situation.Scheme < 2) { att = code % 2; dist = (code / 2) % 4; action = code / 8; ready = 0; return; }
            if (code < 8) { action = 0; ready = 0; dist = code / 2; att = code % 2; return; }
            int x = code - 8; att = x % 2; dist = (x / 2) % 4; int t = x / 8; ready = t % 3; action = t / 3 + 1;
        }

        static double LogRun(int run) => Math.Log(1 + Math.Min(run, InputProfile.MaxRun), 2);

        int Best(int sit, int prev, int cur, int run)
        {
            sit &= 127;
            long key = ((long)sit << 32) | ((long)prev << 20) | ((long)cur << 8) | (long)Math.Min(run, InputProfile.MaxRun);
            if (index.memo.TryGetValue(key, out int m)) return m;
            int best = cur, k = index.k;
            if (index.byCurrent.TryGetValue(cur, out var list))
            {
                Parts(sit, out int a0, out int r0, out int d0, out int t0);
                double lr = LogRun(run);
                var scored = new List<(double d, int i, KnnIndex.Context c)>(list.Count);
                foreach (var c in list)
                {
                    Parts(c.Sit, out int a, out int r, out int d, out int t);
                    double dist = (a != a0 ? 3 : 0) + Math.Abs(r - r0) + Math.Abs(d - d0) + (t != t0 ? 2 : 0) +
                                  (c.Prev != prev ? 1.5 : 0) + Math.Abs(LogRun(c.Run) - lr);
                    scored.Add((dist, scored.Count, c));
                }
                scored.Sort((x, y) => x.d != y.d ? x.d.CompareTo(y.d) : x.i.CompareTo(y.i));
                var votes = new Dictionary<int, double>();
                int taken = 0;
                foreach (var (d, _, c) in scored)
                {
                    double wgt = 1 / (1 + d);
                    foreach (var kv in c.Next) { votes.TryGetValue(kv.Key, out double v); votes[kv.Key] = v + wgt * kv.Value; }
                    taken += c.Total;
                    if (taken >= k) break;
                }
                votes.TryGetValue(cur, out double hold);
                double top = hold;
                foreach (var kv in votes) if (kv.Value > top) { top = kv.Value; best = kv.Key; }
            }
            index.memo[key] = best;
            return best;
        }

        public ushort Predict(IRemoteHistory h, int frame)
        {
            int kk = h.LastConfirmed;
            if (kk < 0) return 0;
            if (cacheK != kk)
            {
                cacheK = kk; cacheTo = kk; cached.Clear();

                cCur = Situation.Relative(InputProfile.Symbol(h.Confirmed(kk)), h.SituationBefore(kk));
                cRun = 1; cPrev = InputProfile.NoSymbol;
                for (int f = kk - 1; f >= 0 && f > kk - 120; f--)
                {
                    int s = Situation.Relative(InputProfile.Symbol(h.Confirmed(f)), h.SituationBefore(f));
                    if (s == cCur) { if (cRun < InputProfile.MaxRun) cRun++; }
                    else { cPrev = s; break; }
                }
            }
            while (cacheTo < frame)
            {
                int f = cacheTo + 1, sit = h.SituationBefore(f);
                int next = Best(sit, cPrev, cCur, cRun);
                InputProfile.Advance(ref cPrev, ref cCur, ref cRun, next);
                cached.Add((ushort)Situation.Relative(next, sit));
                cacheTo = f;
            }
            return cached[frame - kk - 1];
        }
    }
}
