// LabModel.cs

using System;
using System.Collections.Generic;
using DFIR.Core.Prediction;
using DFIR.Core.Sim;

namespace DFIR.RollbackLab
{
    sealed class LNode
    {
        public int Total, Count;
        public ushort[] Sym = new ushort[2];
        public int[] Cnt = new int[2];

        public int CountOf(int s)
        {
            for (int i = 0; i < Count; i++) if (Sym[i] == s) return Cnt[i];
            return 0;
        }

        public void Add(int s, int n)
        {
            Total += n;
            for (int i = 0; i < Count; i++) if (Sym[i] == s) { Cnt[i] += n; return; }
            if (Count == Sym.Length) { Array.Resize(ref Sym, Count * 2); Array.Resize(ref Cnt, Count * 2); }
            Sym[Count] = (ushort)s; Cnt[Count] = n; Count++;
        }
    }

    struct Track
    {
        public int Prev2, Prev, Cur, Run, PrevRun, LastClass, Since;

        public void Start(int sym, int sit)
        {
            Prev2 = Prev = InputProfile.NoSymbol; Cur = sym; Run = 1; PrevRun = 0;
            LastClass = ExpertSet.ActionReady(sit); Since = 15;
        }
        public void See(int sit)
        {
            int c = ExpertSet.ActionReady(sit);
            if (c != LastClass) { LastClass = c; Since = 0; }
            else if (Since < 15) Since++;
        }

        public void Advance(int next)
        {
            if (next == Cur) { if (Run < InputProfile.MaxRun) Run++; }
            else { Prev2 = Prev; Prev = Cur; PrevRun = Run; Cur = next; Run = 1; }
        }
    }

    enum Field
    {
        Cur, Run, Prev, Prev2, Sit, Act, ActR, D4, Att, Fd, Fd2, OAir, Proj, OAtk, Meter, Corner, OCls, Since, PRun, Can, Run4,
    }

    sealed class ExpertSet
    {
        public const string GameLevels = "cur cur+run cur+run+sit cur+run+prev cur+run+prev+sit";

        public readonly string Spec;
        public readonly int Count;
        public readonly string[] Names;
        readonly Field[][] fields;

        public ExpertSet(string spec)
        {
            Spec = spec;
            Names = spec.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Count = Names.Length;
            fields = new Field[Count][];
            for (int i = 0; i < Count; i++)
            {
                var parts = Names[i].Split('+');
                fields[i] = new Field[parts.Length];
                for (int j = 0; j < parts.Length; j++) fields[i][j] = (Field)Enum.Parse(typeof(Field), parts[j], true);
            }
        }
        public static int ActionReady(int sit)
        {
            int code = Situation.OwnContext(sit);
            return code < 8 ? 0 : 1 + (code - 8) / 8;
        }

        static int Value(Field f, in Track t, int sit, uint extra)
        {
            int code = Situation.OwnContext(sit);
            switch (f)
            {
                case Field.Cur: return t.Cur;
                case Field.Run: return InputProfile.RunBucket(t.Run);
                case Field.Run4: return t.Run <= 1 ? 0 : t.Run <= 3 ? 1 : t.Run <= 8 ? 2 : t.Run <= 20 ? 3 : 4;
                case Field.Prev: return t.Prev;
                case Field.Prev2: return t.Prev2;
                case Field.Sit: return code;
                case Field.Act: return code < 8 ? 0 : (code - 8) / 24 + 1;
                case Field.ActR: return code < 8 ? 0 : 1 + (code - 8) / 8;
                case Field.D4: return code < 8 ? code / 2 : ((code - 8) / 2) % 4;
                case Field.Att: return code & 1;
                case Field.Fd: return (int)(extra & 31);
                case Field.Fd2: return (int)(extra & 31) >> 1;
                case Field.OAir: return (int)(extra >> Feat.OppAirShift) & 3;
                case Field.Proj: return (int)(extra >> Feat.ProjShift) & 3;
                case Field.OAtk: return (int)(extra >> Feat.OppAttackShift) & 3;
                case Field.Meter: return (extra & Feat.MeterBit) != 0 ? 1 : 0;
                case Field.Corner: return (extra & Feat.CornerBit) != 0 ? 1 : 0;
                case Field.OCls: return (int)(extra >> Feat.OppClassShift) & 3;
                case Field.Can: return (extra & Feat.CanActBit) != 0 ? 1 : 0;
                case Field.Since: return t.Since <= 2 ? t.Since : t.Since <= 5 ? 3 : 4;
                case Field.PRun: return InputProfile.RunBucket(t.PrevRun);
                default: throw new ArgumentOutOfRangeException(nameof(f));
            }
        }

        public void Keys(in Track t, int sit, uint extra, ulong[] keys)
        {
            for (int i = 0; i < Count; i++)
            {
                ulong h = (ulong)(i + 1) * 0x9E3779B97F4A7C15UL;
                var fs = fields[i];
                for (int j = 0; j < fs.Length; j++)
                {
                    h = (h ^ (ulong)(Value(fs[j], t, sit, extra) + 1 + ((int)fs[j] << 12))) * 0xBF58476D1CE4E5B9UL;
                    h ^= h >> 29;
                }
                keys[i] = h;
            }
        }
    }

    sealed class LTable
    {
        readonly Dictionary<ulong, LNode> nodes = new Dictionary<ulong, LNode>();
        public long Frames;
        public int NodeCount => nodes.Count;

        public LNode Get(ulong key) { nodes.TryGetValue(key, out var n); return n; }

        public void Add(ulong[] keys, int count, int next)
        {
            for (int i = 0; i < count; i++)
            {
                if (!nodes.TryGetValue(keys[i], out var n)) nodes[keys[i]] = n = new LNode();
                n.Add(next, 1);
            }
            Frames++;
        }

        public void Merge(LTable o)
        {
            foreach (var kv in o.nodes)
            {
                if (!nodes.TryGetValue(kv.Key, out var n)) nodes[kv.Key] = n = new LNode();
                for (int i = 0; i < kv.Value.Count; i++) n.Add(kv.Value.Sym[i], kv.Value.Cnt[i]);
            }
            Frames += o.Frames;
        }

        public void AddStream(ExpertSet set, Match m)
        {
            if (m.Frames < 2) return;
            var keys = new ulong[set.Count];
            var inp = m.Inputs[m.Side];
            var t = new Track();
            t.Start(Situation.Relative(InputProfile.Symbol(inp[0]), m.Situations[0]), m.Situations[0]);
            for (int f = 1; f < m.Frames; f++)
            {
                int sit = m.Situations[f];
                t.See(sit);
                set.Keys(t, sit, m.Extra[f], keys);
                int next = Situation.Relative(InputProfile.Symbol(inp[f]), sit);
                Add(keys, set.Count, next);
                t.Advance(next);
            }
        }

        public long ApproxBytes()
        {
            long b = 0;
            foreach (var n in nodes.Values) b += 12 + 6L * n.Count;
            return b;
        }
    }

    sealed class MixWeights
    {
        public const int Buckets = 8;
        public readonly double[] W;
        public readonly int Experts, Sources;
        public int PerExpert => Sources * Buckets * 2;
        public MixWeights(int experts, int sources = 2)
        {
            Experts = experts; Sources = sources;
            W = new double[experts * PerExpert];
            for (int i = 0; i < W.Length; i++) W[i] = 1;
        }
        public static int Bucket(long n) { int b = 0; while (n > 1 && b < Buckets - 1) { n >>= 1; b++; } return b; }
        public int Index(int expert, int source, long n, bool single) => ((expert * Sources + source) * Buckets + Bucket(n)) * 2 + (single ? 1 : 0);
    }

    sealed class GateWeights
    {
        public double Bias, MixWeight = 1;
        public readonly double[] V;
        public GateWeights(int size) { V = new double[size]; }
    }

    sealed class LabModel
    {
        public readonly ExpertSet Set;
        readonly LTable own, chr;
        LTable match;
        readonly ProfileOptions o;
        readonly MixWeights mix;
        readonly bool adapt;
        public int ChangeBias = 100;

        readonly ulong[] keys;
        readonly LNode[] la, lb, lc;
        readonly int[] cand = new int[300];
        readonly long[] score = new long[300], prob = new long[300];
        readonly double[] p = new double[300];
        const long One = 1L << 20, Unit = 1024;

        public LabModel(ExpertSet set, LTable own, LTable chr, ProfileOptions options, MixWeights mix, bool adapt)
        {
            Set = set; this.own = own; this.chr = chr; o = options; this.mix = mix; this.adapt = adapt;
            keys = new ulong[set.Count];
            la = new LNode[set.Count]; lb = new LNode[set.Count]; lc = new LNode[set.Count];
            int maxComps = set.Count * Math.Max(3, mix?.Sources ?? 0);   // mix null = chain only, no components
            compIdx = new int[maxComps]; compSlot = new int[maxComps]; compW = new double[maxComps]; compN = new long[maxComps];
            compA = new LNode[maxComps]; compB = new LNode[maxComps];
            BeginMatch();
        }

        public void BeginMatch() { match = adapt ? new LTable() : null; adaptLog = null; }

        public void Prepare(in Track t, int sit, uint extra)
        {
            Set.Keys(t, sit, extra, keys);
            for (int i = 0; i < Set.Count; i++)
            {
                la[i] = own?.Get(keys[i]);
                lb[i] = match?.Get(keys[i]);
                lc[i] = chr?.Get(keys[i]);
            }
        }

        public void Learn(int cur, int next)
        {
            if (mix != null && AdaptRate > 0) Adapt(cur, next);
            match?.Add(keys, Set.Count, next);
        }

        int AddAll(LNode x, int n)
        {
            if (x == null) return n;
            for (int i = 0; i < x.Count; i++)
            {
                int s = x.Sym[i], j = 0;
                while (j < n && cand[j] != s) j++;
                if (j == n && n < cand.Length) cand[n++] = s;
            }
            return n;
        }
        public int Best(int cur) => mix == null ? BestChain(cur) : Gate != null ? BestGated(cur) : BestMixture(cur, -1, out _);

        public GateWeights Gate;
        public bool TraceGate;
        int lastN;
        double lastZ;

        static double Stretch(double pc)
        {
            if (pc < 3e-4) pc = 3e-4; else if (pc > 1 - 3e-4) pc = 1 - 3e-4;
            return Math.Log(pc / (1 - pc));
        }

        double CompStretch(int k, int cur) => Stretch(((1 - ShareOf(k, cur)) * compN[k] + 0.1) / (compN[k] + 0.2));

        double MixStretch() => Stretch(1 - p[0] / lastZ);

        int BestGated(int cur)
        {
            BestMixture(cur, -1, out _);
            int n = lastN, alt = -1;
            double others = 0;
            for (int i = 1; i < n; i++) { others += p[i]; if (alt < 0 || p[i] > p[alt] || (p[i] == p[alt] && cand[i] < cand[alt])) alt = i; }
            if (alt < 0 || others <= 0) return cur;
            double logit = Gate.Bias + Gate.MixWeight * MixStretch();
            for (int k = 0; k < comps; k++) logit += Gate.V[compIdx[k]] * CompStretch(k, cur);
            double pc = 1 / (1 + Math.Exp(-logit));
            return pc * (p[alt] / others) * 100 > (1 - pc) * ChangeBias ? cand[alt] : cur;
        }

        int BestChain(int cur)
        {
            bool hasPlayer = own != null || match != null;
            bool usePlayer = hasPlayer && (la[0]?.Total ?? 0) + (lb[0]?.Total ?? 0) > 0;
            bool useChar = chr != null;
            if (!usePlayer && !useChar) return cur;

            int n = 0;
            cand[n++] = cur;
            for (int level = 0; level < Set.Count; level++)
            {
                if (!usePlayer) { la[level] = null; lb[level] = null; }
                n = AddAll(la[level], n); n = AddAll(lb[level], n); n = AddAll(lc[level], n);
            }
            for (int i = 0; i < n; i++) prob[i] = i == 0 ? One : 0;
            for (int level = 0; level < Set.Count; level++)
            {
                var a = la[level]; var b = lb[level]; var c = lc[level];
                long nc = c?.Total ?? 0, total = 0;
                int distinct = 0;
                for (int i = 0; i < n; i++)
                {
                    int s = cand[i];
                    long e;
                    if (!usePlayer) e = Unit * (c?.CountOf(s) ?? 0);
                    else
                    {
                        long pl = (a?.CountOf(s) ?? 0) + (long)o.MatchWeight * (b?.CountOf(s) ?? 0);
                        e = Unit * pl + (nc > 0 ? Unit * o.BlendK * c.CountOf(s) / nc : 0);
                    }
                    score[i] = e;
                    total += e;
                    if (e > 0) distinct++;
                }
                if (total == 0) continue;
                long d = distinct * Unit * o.BackoffWeight / 100;
                for (int i = 0; i < n; i++) prob[i] = (score[i] * One + d * prob[i]) / (total + d);
            }
            int best = 0;
            for (int i = 1; i < n; i++)
                if (prob[i] > prob[best] || (prob[i] == prob[best] && best != 0 && cand[i] < cand[best])) best = i;
            if (ChangeBias != 100)
            {
                int alt = -1;
                for (int i = 1; i < n; i++) if (alt < 0 || prob[i] > prob[alt]) alt = i;
                best = alt > 0 && prob[alt] * 100 > prob[0] * ChangeBias ? alt : 0;
            }
            if (!usePlayer && cand[best] != cur && prob[best] * 100 < o.CharacterConfidence * One) return cur;
            return cand[best];
        }

        public List<(int index, float q)> Trace;

        public double AdaptRate;
        double[] adaptLog;

        int comps;
        readonly int[] compIdx, compSlot;
        readonly double[] compW;
        readonly long[] compN;
        readonly LNode[] compA, compB;

        void AddComp(int expert, int source, LNode a, LNode b)
        {
            long n = (a?.Total ?? 0) + (long)o.MatchWeight * (b?.Total ?? 0);
            if (n <= 0) return;
            bool single = a != null && b != null ? a.Count == 1 && b.Count == 1 && a.Sym[0] == b.Sym[0] : (a ?? b).Count == 1;
            int k = comps++;
            compIdx[k] = mix.Index(expert, source, n, single);
            compSlot[k] = expert * mix.Sources + source;
            compW[k] = mix.W[compIdx[k]] * (adaptLog != null ? Math.Exp(adaptLog[compSlot[k]]) : 1);
            compN[k] = n; compA[k] = a; compB[k] = b;
        }

        void BuildComps()
        {
            comps = 0;
            for (int e = 0; e < Set.Count; e++)
            {
                if (mix.Sources == 3)
                {
                    AddComp(e, 0, la[e], null);
                    if (lb[e] != null && lb[e].Total > 0) { int k = comps; AddCompMatch(e, lb[e]); }
                    AddComp(e, 2, lc[e], null);
                }
                else
                {
                    if (la[e] != null || lb[e] != null) AddComp(e, 0, la[e], lb[e]);
                    AddComp(e, 1, lc[e], null);
                }
            }
        }

        void AddCompMatch(int expert, LNode b)
        {
            int k = comps++;
            compIdx[k] = mix.Index(expert, 1, b.Total, b.Count == 1);
            compSlot[k] = expert * mix.Sources + 1;
            compW[k] = mix.W[compIdx[k]] * (adaptLog != null ? Math.Exp(adaptLog[compSlot[k]]) : 1);
            compN[k] = b.Total; compA[k] = b; compB[k] = null;
        }

        double ShareOf(int k, int s) =>
            ((compA[k]?.CountOf(s) ?? 0) + (compB[k] != null ? (double)o.MatchWeight * compB[k].CountOf(s) : 0)) / compN[k];

        int Slot(int s, ref int n)
        {
            int j = 0;
            while (j < n && cand[j] != s) j++;
            if (j == n) { if (n >= cand.Length) return -1; cand[n++] = s; p[j] = 0; }
            return j;
        }

        int BestMixture(int cur, int truth, out double pTruth)
        {
            BuildComps();
            int n = 0;
            cand[n++] = cur;
            p[0] = 1;
            double z = 1;
            for (int k = 0; k < comps; k++)
            {
                double inv = compW[k] / compN[k];
                var a = compA[k]; var b = compB[k];
                if (a != null) for (int i = 0; i < a.Count; i++) { int j = Slot(a.Sym[i], ref n); if (j >= 0) p[j] += a.Cnt[i] * inv; }
                if (b != null) { double invB = inv * o.MatchWeight; for (int i = 0; i < b.Count; i++) { int j = Slot(b.Sym[i], ref n); if (j >= 0) p[j] += b.Cnt[i] * invB; } }
                z += compW[k];
            }
            lastN = n; lastZ = z;
            if (Trace != null && TraceGate)
            {
                Trace.Clear();
                Trace.Add((-1, truth != cur ? 1f : 0f));
                Trace.Add((-3, (float)MixStretch()));
                for (int k = 0; k < comps; k++) Trace.Add((compIdx[k], (float)CompStretch(k, cur)));
            }
            else if (Trace != null)
            {
                Trace.Clear();
                Trace.Add((-1, truth == cur ? 1f : 0f));
                for (int k = 0; k < comps; k++) Trace.Add((compIdx[k], truth < 0 ? 0f : (float)ShareOf(k, truth)));
            }
            int best = 0;
            for (int i = 1; i < n; i++)
                if (p[i] > p[best] || (p[i] == p[best] && best != 0 && cand[i] < cand[best])) best = i;
            if (ChangeBias != 100)
            {
                int alt = -1;
                for (int i = 1; i < n; i++) if (alt < 0 || p[i] > p[alt]) alt = i;
                best = alt > 0 && p[alt] * 100 > p[0] * ChangeBias ? alt : 0;
            }
            pTruth = 0;
            if (truth >= 0) { for (int i = 0; i < n; i++) if (cand[i] == truth) pTruth = p[i] / z; }
            return cand[best];
        }

        public int BestTraced(int cur, int truth, out double pTruth) => BestMixture(cur, truth, out pTruth);

        void Adapt(int cur, int next)
        {
            BuildComps();
            double z = 1, pz = next == cur ? 1 : 0;
            for (int k = 0; k < comps; k++) { z += compW[k]; pz += compW[k] * ShareOf(k, next); }
            if (pz < 1e-6 * z) pz = 1e-6 * z;
            adaptLog ??= new double[Set.Count * mix.Sources];
            for (int k = 0; k < comps; k++)
            {
                double g = compW[k] * ShareOf(k, next) / pz - compW[k] / z;
                double v = adaptLog[compSlot[k]] + AdaptRate * g;
                adaptLog[compSlot[k]] = v > 3 ? 3 : v < -3 ? -3 : v;
            }
        }
    }

    sealed class LabPredictor : IInputPredictor
    {
        readonly LabModel model;
        readonly ProfileOptions o;
        const int MaxRollout = 64, LearnWindow = 128;

        Track l, r;
        bool started;
        int learned;
        sbyte[] guardRing;
        int guardPos, guardSum;
        bool useStandard;
        int cachedFrom = int.MinValue, cachedSteps;
        readonly ushort[] cached = new ushort[MaxRollout];

        public string Name { get; }

        public LabPredictor(string name, LabModel model, ProfileOptions options)
        {
            Name = name; this.model = model; o = options;
            BeginMatch();
        }

        public void BeginMatch()
        {
            model.BeginMatch();
            cachedFrom = int.MinValue;
            learned = -1;
            started = false;
            guardRing = o.Guard ? new sbyte[Math.Max(1, o.GuardWindow)] : null;
            guardPos = guardSum = 0;
            useStandard = false;
        }

        public ushort Predict(IRemoteHistory h, int frame)
        {
            int k = h.LastConfirmed;
            int steps = frame - k;
            if (steps <= 0) throw new ArgumentOutOfRangeException(nameof(frame));
            if (k < 0) return 0;
            var lab = h as IExtraHistory;
            if (k > learned) Learn(h, lab, k);
            if (useStandard) return (ushort)InputProfile.Symbol(h.Confirmed(k));
            if (steps > MaxRollout) steps = MaxRollout;
            if (cachedFrom != k) { cachedFrom = k; cachedSteps = 0; r = l; }
            while (cachedSteps < steps)
            {
                int g = k + 1 + cachedSteps;
                int sit = h.SituationBefore(g);
                r.See(sit);
                model.Prepare(r, sit, lab?.ExtraBefore(g) ?? 0);
                int next = model.Best(r.Cur);
                cached[cachedSteps++] = (ushort)Situation.Relative(next, sit);
                r.Advance(next);
            }
            return cached[steps - 1];
        }

        void Learn(IRemoteHistory h, IExtraHistory lab, int k)
        {
            if (k - learned > LearnWindow) { learned = k - LearnWindow; started = false; }
            for (int f = learned + 1; f <= k; f++)
            {
                int sit = h.SituationBefore(f);
                int sym = Situation.Relative(InputProfile.Symbol(h.Confirmed(f)), sit);
                if (!started) { l.Start(sym, sit); started = true; continue; }
                l.See(sit);
                model.Prepare(l, sit, lab?.ExtraBefore(f) ?? 0);
                if (guardRing != null)
                {
                    int guess = model.Best(l.Cur);
                    int d = (guess == sym ? 1 : 0) - (l.Cur == sym ? 1 : 0);
                    guardSum += d - guardRing[guardPos];
                    guardRing[guardPos] = (sbyte)d;
                    guardPos = (guardPos + 1) % guardRing.Length;
                }
                model.Learn(l.Cur, sym);
                l.Advance(sym);
            }
            learned = k;
            useStandard = guardRing != null && guardSum < -o.GuardMargin;
        }
    }
}
