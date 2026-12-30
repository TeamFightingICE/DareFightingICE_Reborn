// Gru.cs

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using DFIR.Core.Prediction;

namespace DFIR.RollbackLab
{
    sealed class GruModel
    {
        public readonly int H, E = 16, S = 16, PE, V, D, Players;
        public readonly int[] SymbolOf;

        readonly Dictionary<int, int> indexOf = new Dictionary<int, int>();
        public float[] W;

        readonly int oEmb, oSit, oPl, oWz, oWr, oWn, oUz, oUr, oUn, oBz, oBr, oBn, oBun, oWo, oBo;
        public int ParameterCount => W.Length;
        public string Label = "";
        public double TrainSeconds, FinalLoss, FinalAccuracy;
        public int Epochs, TrainFrames;

        public const int SitCodes = 128, RunFeatures = 2;

        public GruModel(IEnumerable<int> symbols, int hidden, int players, int playerEmbedding, int seed)
        {
            H = hidden; Players = players; PE = players > 0 ? playerEmbedding : 0;
            var vocab = new List<int> { -1 };
            foreach (var s in symbols) if (!indexOf.ContainsKey(s)) { indexOf[s] = vocab.Count; vocab.Add(s); }
            SymbolOf = vocab.ToArray();
            V = vocab.Count;
            D = E + S + RunFeatures + PE;
            int o = 0;
            int Take(int n) { int at = o; o += n; return at; }
            oEmb = Take(V * E); oSit = Take(SitCodes * S); oPl = Take(Math.Max(0, Players * PE));
            oWz = Take(H * D); oWr = Take(H * D); oWn = Take(H * D);
            oUz = Take(H * H); oUr = Take(H * H); oUn = Take(H * H);
            oBz = Take(H); oBr = Take(H); oBn = Take(H); oBun = Take(H);
            oWo = Take(V * H); oBo = Take(V);
            W = new float[o];
            var rng = new Random(seed);
            void Init(int at, int n, double scale) { for (int i = 0; i < n; i++) W[at + i] = (float)((rng.NextDouble() * 2 - 1) * scale); }
            Init(oEmb, V * E, 0.3); Init(oSit, SitCodes * S, 0.3); Init(oPl, Players * PE, 0.3);
            double sx = 1 / Math.Sqrt(D), sh = 1 / Math.Sqrt(H);
            Init(oWz, H * D, sx); Init(oWr, H * D, sx); Init(oWn, H * D, sx);
            Init(oUz, H * H, sh); Init(oUr, H * H, sh); Init(oUn, H * H, sh);
            Init(oWo, V * H, sh);
            for (int i = 0; i < H; i++) W[oBz + i] = 1f;
        }

        public int Index(int relSymbol) => indexOf.TryGetValue(relSymbol, out int i) ? i : 0;

        static float Sig(float x) => 1f / (1f + MathF.Exp(-x));

        void Input(float[] x, int prevIndex, int sit, int run, int player)
        {
            Array.Copy(W, oEmb + prevIndex * E, x, 0, E);
            Array.Copy(W, oSit + (sit & 127) * S, x, E, S);
            x[E + S] = Math.Min(run, InputProfile.MaxRun) / (float)InputProfile.MaxRun;
            x[E + S + 1] = run == 1 ? 1f : 0f;
            if (PE > 0)
            {
                if (player >= 0 && player < Players) Array.Copy(W, oPl + player * PE, x, E + S + RunFeatures, PE);
                else Array.Clear(x, E + S + RunFeatures, PE);
            }
        }

        sealed class StepCache
        {
            public float[] X, HPrev, Z, R, N, Q, HNew, P;
            public int Prev, Sit, Player, Target;
            public StepCache(int d, int h, int v) { X = new float[d]; HPrev = new float[h]; Z = new float[h]; R = new float[h]; N = new float[h]; Q = new float[h]; HNew = new float[h]; P = new float[v]; }
        }

        public void Step(float[] h, int prevIndex, int sit, int run, int player, float[] logits, float[] scratchX, float[] scratchH)
        {
            Input(scratchX, prevIndex, sit, run, player);
            Forward(scratchX, h, scratchH, null);
            Array.Copy(scratchH, h, H);
            if (logits != null) Output(h, logits);
        }

        void Forward(float[] x, float[] h, float[] hNew, StepCache c)
        {
            for (int i = 0; i < H; i++)
            {
                float az = W[oBz + i], ar = W[oBr + i], an = W[oBn + i], q = W[oBun + i];
                int wz = oWz + i * D, wr = oWr + i * D, wn = oWn + i * D;
                for (int j = 0; j < D; j++) { float xj = x[j]; az += W[wz + j] * xj; ar += W[wr + j] * xj; an += W[wn + j] * xj; }
                int uz = oUz + i * H, ur = oUr + i * H, un = oUn + i * H;
                for (int j = 0; j < H; j++) { float hj = h[j]; az += W[uz + j] * hj; ar += W[ur + j] * hj; q += W[un + j] * hj; }
                float z = Sig(az), r = Sig(ar), n = MathF.Tanh(an + r * q);
                hNew[i] = (1 - z) * n + z * h[i];
                if (c != null) { c.Z[i] = z; c.R[i] = r; c.N[i] = n; c.Q[i] = q; }
            }
        }

        public void Output(float[] h, float[] logits)
        {
            for (int v = 0; v < V; v++)
            {
                float a = W[oBo + v];
                int w = oWo + v * H;
                for (int j = 0; j < H; j++) a += W[w + j] * h[j];
                logits[v] = a;
            }
        }

        public int Best(float[] logits, int holdIndex)
        {
            if (V <= 1) return 0;   // --character-pool 0: only the unknown class
            int best = holdIndex > 0 ? holdIndex : 1;
            for (int v = 1; v < V; v++) if (logits[v] > logits[best]) best = v;
            return best;
        }

        public sealed class Sequence
        {
            public int[] Index, Sit, Run;
            public int Player = -1;
        }

        public Sequence Encode(ushort[] inputs, ushort[] situations, int frames, int player)
        {
            var s = new Sequence { Index = new int[frames], Sit = new int[frames], Run = new int[frames], Player = player };
            int prevRel = int.MinValue, run = 0;
            for (int f = 0; f < frames; f++)
            {
                int rel = Situation.Relative(InputProfile.Symbol(inputs[f]), situations[f]);
                run = rel == prevRel ? Math.Min(run + 1, InputProfile.MaxRun) : 1;
                prevRel = rel;
                s.Index[f] = Index(rel); s.Sit[f] = situations[f]; s.Run[f] = run;
            }
            return s;
        }

        public void Train(List<Sequence> data, int epochs, int streams = 32, int chunk = 128, double lr = 2e-3, int seed = 1,
                    Action<string> log = null)
        {
            var sw = Stopwatch.StartNew();
            var m = new float[W.Length]; var v2 = new float[W.Length];
            const double b1 = 0.9, b2 = 0.999, eps = 1e-8;
            long t = 0;
            var rng = new Random(seed);
            TrainFrames = data.Sum(d => d.Index.Length);
            for (int epoch = 0; epoch < epochs; epoch++)
            {
                var order = Enumerable.Range(0, data.Count).OrderBy(_ => rng.Next()).ToList();
                var cur = new int[streams]; var pos = new int[streams]; var hs = new float[streams][];
                int next = 0;
                for (int s = 0; s < streams; s++) { cur[s] = next < order.Count ? order[next++] : -1; pos[s] = 1; hs[s] = new float[H]; }
                double lossSum = 0; long count = 0, right = 0;
                var grads = new float[streams][];
                for (int s = 0; s < streams; s++) grads[s] = new float[W.Length];
                var sLoss = new double[streams]; var sCount = new long[streams]; var sRight = new long[streams];
                while (cur.Any(c => c >= 0))
                {
                    Parallel.For(0, streams, s =>
                    {
                        Array.Clear(grads[s], 0, grads[s].Length);
                        sLoss[s] = 0; sCount[s] = 0; sRight[s] = 0;
                        if (cur[s] < 0) return;
                        var seq = data[cur[s]];
                        int end = Math.Min(seq.Index.Length, pos[s] + chunk);
                        Chunk(seq, pos[s], end, hs[s], grads[s], out sLoss[s], out sCount[s], out sRight[s]);
                        pos[s] = end;
                    });
                    // Sum, clip, Adam.
                    var g = grads[0];
                    long n = 0;
                    for (int s = 0; s < streams; s++) { n += sCount[s]; lossSum += sLoss[s]; right += sRight[s]; }
                    count += n;
                    if (n > 0)
                    {
                        Parallel.For(0, (W.Length + 4095) / 4096, blk =>
                        {
                            int a = blk * 4096, b = Math.Min(W.Length, a + 4096);
                            for (int i = a; i < b; i++)
                            {
                                float sum = 0;
                                for (int s = 0; s < streams; s++) sum += grads[s][i];
                                g[i] = sum / n;
                            }
                        });
                        double norm = Math.Sqrt(g.Sum(x => (double)x * x));
                        float clip = norm > 1.0 ? (float)(1.0 / norm) : 1f;
                        t++;
                        double c1 = 1 - Math.Pow(b1, t), c2 = 1 - Math.Pow(b2, t);
                        for (int i = 0; i < W.Length; i++)
                        {
                            float gi = g[i] * clip;
                            m[i] = (float)(b1 * m[i] + (1 - b1) * gi);
                            v2[i] = (float)(b2 * v2[i] + (1 - b2) * gi * gi);
                            W[i] -= (float)(lr * (m[i] / c1) / (Math.Sqrt(v2[i] / c2) + eps));
                        }
                    }
                    for (int s = 0; s < streams; s++)
                        if (cur[s] >= 0 && pos[s] >= data[cur[s]].Index.Length)
                        {
                            cur[s] = next < order.Count ? order[next++] : -1;
                            pos[s] = 1;
                            Array.Clear(hs[s], 0, H);
                        }
                }
                FinalLoss = lossSum / Math.Max(1, count);
                FinalAccuracy = (double)right / Math.Max(1, count);
                log?.Invoke($"  {Label} epoch {epoch + 1}/{epochs}: loss {FinalLoss:0.0000}, next-frame accuracy {FinalAccuracy:P2}, {sw.Elapsed.TotalSeconds:0} s");
            }
            Epochs = epochs;
            TrainSeconds = sw.Elapsed.TotalSeconds;
        }

        public static double GradientCheck(int seed = 3)
        {
            var rng = new Random(seed);
            var syms = Enumerable.Range(0, 6).Select(i => i * 3).ToList();
            var m = new GruModel(syms, 8, 3, 4, seed);
            var seq = new Sequence { Index = new int[40], Sit = new int[40], Run = new int[40], Player = 1 };
            for (int f = 0; f < 40; f++) { seq.Index[f] = 1 + rng.Next(m.V - 1); seq.Sit[f] = rng.Next(128); seq.Run[f] = 1 + rng.Next(10); }
            var h0 = new float[m.H];
            for (int i = 0; i < m.H; i++) h0[i] = (float)(rng.NextDouble() - 0.5);
            double Loss()
            {
                var g0 = new float[m.W.Length];
                m.Chunk(seq, 1, 40, (float[])h0.Clone(), g0, out double l, out _, out _);
                return l;
            }
            var g = new float[m.W.Length];
            m.Chunk(seq, 1, 40, (float[])h0.Clone(), g, out _, out _, out _);
            double worst = 0;
            for (int s = 0; s < 300; s++)
            {
                int i = rng.Next(m.W.Length);
                float keep = m.W[i];
                const float eps = 1e-2f;
                m.W[i] = keep + eps; double lp = Loss();
                m.W[i] = keep - eps; double lm = Loss();
                m.W[i] = keep;
                double num = (lp - lm) / (2 * eps), ana = g[i];
                double err = Math.Abs(num - ana) / Math.Max(1e-3, Math.Abs(num) + Math.Abs(ana));
                if (err > worst) worst = err;
            }
            return worst;
        }

        void Chunk(Sequence seq, int from, int to, float[] h, float[] g, out double loss, out long count, out long right)
        {
            int T = to - from;
            var cache = new StepCache[T];
            var hcur = (float[])h.Clone();
            loss = 0; count = 0; right = 0;
            for (int k = 0; k < T; k++)
            {
                int f = from + k;
                var c = cache[k] = new StepCache(D, H, V);
                c.Prev = seq.Index[f - 1]; c.Sit = seq.Sit[f]; c.Player = seq.Player; c.Target = seq.Index[f];
                Input(c.X, c.Prev, c.Sit, seq.Run[f - 1], seq.Player);
                Array.Copy(hcur, c.HPrev, H);
                Forward(c.X, hcur, c.HNew, c);
                Array.Copy(c.HNew, hcur, H);
                Output(c.HNew, c.P);

                float max = c.P.Max(); double z = 0;
                for (int v = 0; v < V; v++) { c.P[v] = MathF.Exp(c.P[v] - max); z += c.P[v]; }
                int arg = 1;
                for (int v = 0; v < V; v++) { c.P[v] = (float)(c.P[v] / z); if (v > 0 && c.P[v] > c.P[arg]) arg = v; }
                loss += -Math.Log(Math.Max(1e-12, c.P[c.Target]));
                if (arg == c.Target) right++;
                count++;
            }
            Array.Copy(hcur, h, H);

            var dh = new float[H];
            var dhPrev = new float[H];
            var dzp = new float[H]; var drp = new float[H]; var dnp = new float[H]; var dq = new float[H];
            for (int k = T - 1; k >= 0; k--)
            {
                var c = cache[k];
                for (int v = 0; v < V; v++)
                {
                    float dl = c.P[v] - (v == c.Target ? 1f : 0f);
                    g[oBo + v] += dl;
                    int w = oWo + v * H;
                    for (int j = 0; j < H; j++) { g[w + j] += dl * c.HNew[j]; dh[j] += W[w + j] * dl; }
                }
                Array.Clear(dhPrev, 0, H);
                for (int i = 0; i < H; i++)
                {
                    float z = c.Z[i], r = c.R[i], n = c.N[i];
                    float dn = dh[i] * (1 - z);
                    float dz = dh[i] * (c.HPrev[i] - n);
                    dhPrev[i] += dh[i] * z;
                    dnp[i] = dn * (1 - n * n);
                    dq[i] = dnp[i] * r;
                    drp[i] = dnp[i] * c.Q[i] * r * (1 - r);
                    dzp[i] = dz * z * (1 - z);
                }
                var dx = new float[D];
                for (int i = 0; i < H; i++)
                {
                    g[oBz + i] += dzp[i]; g[oBr + i] += drp[i]; g[oBn + i] += dnp[i]; g[oBun + i] += dq[i];
                    int wz = oWz + i * D, wr = oWr + i * D, wn = oWn + i * D;
                    for (int j = 0; j < D; j++)
                    {
                        float xj = c.X[j];
                        g[wz + j] += dzp[i] * xj; g[wr + j] += drp[i] * xj; g[wn + j] += dnp[i] * xj;
                        dx[j] += W[wz + j] * dzp[i] + W[wr + j] * drp[i] + W[wn + j] * dnp[i];
                    }
                    int uz = oUz + i * H, ur = oUr + i * H, un = oUn + i * H;
                    for (int j = 0; j < H; j++)
                    {
                        float hj = c.HPrev[j];
                        g[uz + j] += dzp[i] * hj; g[ur + j] += drp[i] * hj; g[un + j] += dq[i] * hj;
                        dhPrev[j] += W[uz + j] * dzp[i] + W[ur + j] * drp[i] + W[un + j] * dq[i];
                    }
                }
                for (int j = 0; j < E; j++) g[oEmb + c.Prev * E + j] += dx[j];
                for (int j = 0; j < S; j++) g[oSit + (c.Sit & 127) * S + j] += dx[E + j];
                if (PE > 0 && c.Player >= 0 && c.Player < Players)
                    for (int j = 0; j < PE; j++) g[oPl + c.Player * PE + j] += dx[E + S + RunFeatures + j];
                Array.Copy(dhPrev, dh, H);
            }
        }
    }

    sealed class GruPredictor : IInputPredictor
    {
        readonly GruModel model;
        readonly int player;
        readonly float[] hConf, hRoll, logits, sx, sh;
        int processed;
        int prevRel, prevIndex, run;

        int cacheK = -1, cacheTo;
        int cachePrevIndex, cachePrevRel, cacheRun;
        readonly List<ushort> cached = new List<ushort>();

        public string Name { get; }

        public GruPredictor(GruModel model, int player, string name)
        {
            this.model = model; this.player = player; Name = name;
            hConf = new float[model.H]; hRoll = new float[model.H]; logits = new float[model.V];
            sx = new float[model.D]; sh = new float[model.H];
        }

        public void BeginMatch()
        {
            Array.Clear(hConf, 0, hConf.Length);
            processed = -1; cacheK = -1;
        }

        int Rel(IRemoteHistory h, int f) => Situation.Relative(InputProfile.Symbol(h.Confirmed(f)), h.SituationBefore(f));

        public ushort Predict(IRemoteHistory h, int frame)
        {
            int k = h.LastConfirmed;
            if (k < 0) return 0;

            if (processed < 0)
            {
                prevRel = Rel(h, 0); prevIndex = model.Index(prevRel); run = 1; processed = 0;
            }
            while (processed < k)
            {
                int f = processed + 1;
                model.Step(hConf, prevIndex, h.SituationBefore(f), run, player, null, sx, sh);
                int rel = Rel(h, f);
                run = rel == prevRel ? Math.Min(run + 1, InputProfile.MaxRun) : 1;
                prevRel = rel; prevIndex = model.Index(rel);
                processed = f;
            }
            if (cacheK != k)
            {
                cacheK = k; cacheTo = k; cached.Clear();
                Array.Copy(hConf, hRoll, hConf.Length);
                cachePrevIndex = prevIndex; cachePrevRel = prevRel; cacheRun = run;
            }
            while (cacheTo < frame)
            {
                int f = cacheTo + 1;
                int sit = h.SituationBefore(f);
                model.Step(hRoll, cachePrevIndex, sit, cacheRun, player, logits, sx, sh);
                int best = model.Best(logits, cachePrevIndex);
                int rel = best == 0 ? cachePrevRel : model.SymbolOf[best];
                cacheRun = rel == cachePrevRel ? Math.Min(cacheRun + 1, InputProfile.MaxRun) : 1;
                cachePrevRel = rel; cachePrevIndex = best;
                cached.Add((ushort)Situation.Relative(rel, sit));
                cacheTo = f;
            }
            return cached[frame - k - 1];
        }
    }
}
