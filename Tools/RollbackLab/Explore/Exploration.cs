// Exploration.cs

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DFIR.Core.Prediction;
using DFIR.Core.Sim;

namespace DFIR.RollbackLab
{
    sealed class Variant
    {
        public string Name;
        public ExpertSet Set;
        public MixWeights Mix;
        public int ChangeBias = 100;
        public double AdaptRate;
        public GateWeights Gate;
        public ProfileOptions Opt;
        public Variant With(string name, Action<Variant> change) { var v = (Variant)MemberwiseClone(); v.Name = name; change(v); return v; }
    }

    struct ProxyResult
    {
        public long Frames, Changes, Errors, Missed, Phantom, Wrong;
        public double LogLoss;
        public void Add(ProxyResult o)
        {
            Frames += o.Frames; Changes += o.Changes; Errors += o.Errors; Missed += o.Missed; Phantom += o.Phantom; Wrong += o.Wrong; LogLoss += o.LogLoss;
        }
        public double PerMinute(long x) => Frames == 0 ? 0 : x * 3600.0 / Frames;
    }

    sealed class Lab
    {
        public List<string> Players, Pool;
        public List<int> Characters;
        public Dictionary<string, List<Match>> TrainSet, TestSet;
        public Dictionary<string, Dictionary<int, InputProfile>> PlayerProfiles;
        public Dictionary<string, InputProfile> CharacterProfiles;
        public Dictionary<string, InputProfile[]> GroupsOf;
        public ProfileOptions Opt;
        public int Train, Test, Seed;
        public NetworkCondition Poor;
        public const int DevTrain = 16;

        public string Unit(string p, int c) => p + "@" + DFIR.Core.Sim.Characters.Get(c).Name;
        public IEnumerable<string> Units(string p) => Characters.Select(c => Unit(p, c));

        readonly ConcurrentDictionary<string, Lazy<LTable>> tables = new ConcurrentDictionary<string, Lazy<LTable>>();

        public LTable Own(ExpertSet set, string unit, int n) =>
        tables.GetOrAdd(set.Spec + "|" + unit + "|" + n, _ => new Lazy<LTable>(() =>
        {
            var t = new LTable();
            foreach (var m in TrainSet[unit].Take(n)) t.AddStream(set, m);
            return t;
        })).Value;

        public LTable PoolTable(ExpertSet set, int ch, string without = null) =>
            tables.GetOrAdd(set.Spec + "|pool|" + ch + "|" + without, _ => new Lazy<LTable>(() =>
            {
                var t = new LTable();
                foreach (var q in Pool) if (q != without) t.Merge(Own(set, Unit(q, ch), Train));
                return t;
            })).Value;

        public void Forget(ExpertSet set)
        {
            foreach (var k in tables.Keys.Where(k => k.StartsWith(set.Spec + "|", StringComparison.Ordinal)).ToList()) tables.TryRemove(k, out _);
        }

        public int CharOf(string unit)
        {
            string name = unit.Substring(unit.IndexOf('@') + 1);
            return Characters.First(c => DFIR.Core.Sim.Characters.Get(c).Name == name);
        }

        public IEnumerable<Match> Matches(string unit, bool dev) => dev ? TrainSet[unit].Skip(DevTrain).Take(Train - DevTrain) : TestSet[unit];

        public LabModel Model(Variant v, string unit, bool known, bool dev, string poolWithout = null)
        {
            var own = known ? Own(v.Set, unit, dev ? DevTrain : Train) : null;
            var m = new LabModel(v.Set, own, PoolTable(v.Set, CharOf(unit), poolWithout), v.Opt ?? Opt, v.Mix, true) { ChangeBias = v.ChangeBias, AdaptRate = v.AdaptRate, Gate = v.Gate };
            return m;
        }
    }

    static partial class Program
    {
        static ProxyResult Proxy(LabModel model, IEnumerable<Match> matches)
        {
            var r = new ProxyResult();
            foreach (var m in matches)
            {
                model.BeginMatch();
                var inp = m.Inputs[m.Side];
                var t = new Track();
                t.Start(Situation.Relative(InputProfile.Symbol(inp[0]), m.Situations[0]), m.Situations[0]);
                for (int f = 1; f < m.Frames; f++)
                {
                    int sit = m.Situations[f];
                    t.See(sit);
                    model.Prepare(t, sit, m.Extra[f]);
                    int next = Situation.Relative(InputProfile.Symbol(inp[f]), sit);
                    int guess = model.Best(t.Cur);
                    r.Frames++;
                    if (next != t.Cur) r.Changes++;
                    if (guess != next)
                    {
                        r.Errors++;
                        if (guess == t.Cur) r.Missed++; else if (next == t.Cur) r.Phantom++; else r.Wrong++;
                    }
                    model.Learn(t.Cur, next);
                    t.Advance(next);
                }
            }
            return r;
        }

        static Dictionary<string, ProxyResult> ProxyAll(Lab lab, Variant v, bool known, bool dev)
        {
            var units = lab.Players.SelectMany(p => lab.Units(p).Select(u => (p, u))).ToArray();
            var res = new ProxyResult[units.Length];
            Parallel.For(0, units.Length, i => res[i] = Proxy(lab.Model(v, units[i].u, known, dev), lab.Matches(units[i].u, dev)));
            var by = lab.Players.ToDictionary(p => p, _ => new ProxyResult());
            for (int i = 0; i < units.Length; i++) { var t = by[units[i].p]; t.Add(res[i]); by[units[i].p] = t; }
            return by;
        }

        static Dictionary<string, RollbackStats> EmulateAll(Lab lab, Func<string, IInputPredictor> make, bool dev, bool labEmulator = true, NetworkCondition net = null)
        {
            net ??= lab.Poor;
            var units = lab.Players.SelectMany(p => lab.Units(p).Select(u => (p, u))).ToArray();
            var res = new RollbackStats[units.Length];
            Parallel.For(0, units.Length, i =>
            {
                var t = new RollbackStats();
                foreach (var m in lab.Matches(units[i].u, dev))
                {
                    var arrival = RollbackEmulator.NetworkArrivals(m.Frames, net, m.Seed);
                    var pred = make(units[i].u);
                    t.Add(RollbackEmulator.Run(m.Settings, m.Inputs, m.Frames, m.Side, pred, arrival, labEmulator ? Feat.Of : null));
                }
                res[i] = t;
            });
            var by = lab.Players.ToDictionary(p => p, _ => new RollbackStats());
            for (int i = 0; i < units.Length; i++) by[units[i].p].Add(res[i]);
            return by;
        }

        static Func<string, IInputPredictor> LabMaker(Lab lab, Variant v, bool known, bool dev) =>
            u => new LabPredictor(v.Name, lab.Model(v, u, known, dev), v.Opt ?? lab.Opt);

        static Func<string, IInputPredictor> GameMaker(Lab lab, bool known, bool dev, bool groups) =>
            u => InputPredictors.Create(PredictorType.PlayerCharacter, known ? lab.PlayerProfiles[u][dev ? Lab.DevTrain : lab.Train] : null,
                                        lab.CharacterProfiles[u], lab.Opt, groups ? lab.GroupsOf[u] : null);

        static RollbackStats TotalOf(Dictionary<string, RollbackStats> by)
        {
            var t = new RollbackStats();
            foreach (var s in by.Values) t.Add(s);
            return t;
        }

        static ProxyResult TotalOf(Dictionary<string, ProxyResult> by)
        {
            var t = new ProxyResult();
            foreach (var s in by.Values) t.Add(s);
            return t;
        }

        static string Fx(double x, string fmt = "0.0") => double.IsFinite(x) ? x.ToString(fmt, CultureInfo.InvariantCulture) : "-";   // 0/0 etc.
        static string Pc(double now, double b) => b <= 0 ? "-" : ((now / b - 1) * 100).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "%";

        /// <summary>Paired comparison over players of a per-player number: mean relative change, players better, Wilcoxon p.</summary>
        static string Paired(Lab lab, Func<string, double> now, Func<string, double> baseline)
        {
            var diffs = lab.Players.Select(p => now(p) - baseline(p)).ToList();
            var (_, pv, _, _) = Stats.Wilcoxon(diffs);
            int better = diffs.Count(d => d < 0), worse = diffs.Count(d => d > 0);
            return $"{better}/{worse} | {(pv < 0.001 ? "<0.001" : pv.ToString("0.000", CultureInfo.InvariantCulture))}";
        }

        sealed class MixSamples
        {
            public List<int>[] Starts, Index;
            public List<float>[] Share;
            public long Count;
        }

        static MixSamples CollectMixSamples(Lab lab, ExpertSet set, int keepOneIn = 1, int sources = 2)
        {
            var units = lab.Characters.SelectMany(ch => lab.Pool.Select(q => lab.Unit(q, ch))).ToArray();
            var res = new MixSamples { Starts = new List<int>[units.Length * 2], Index = new List<int>[units.Length * 2], Share = new List<float>[units.Length * 2] };
            var init = new MixWeights(set.Count, sources);
            Parallel.For(0, units.Length, new ParallelOptions { MaxDegreeOfParallelism = 12 }, u =>
            {
                string unit = units[u];
                string q = unit.Substring(0, unit.IndexOf('@'));
                int ch = lab.CharOf(unit);
                var others = new LTable();
                foreach (var o in lab.Pool) if (o != q) others.Merge(lab.Own(set, lab.Unit(o, ch), lab.Train));
                for (int regime = 0; regime < 2; regime++)
                {
                    int j = u * 2 + regime;
                    var model = new LabModel(set, regime == 0 ? lab.Own(set, unit, Lab.DevTrain) : null, others, lab.Opt, init, true);
                    model.Trace = new List<(int, float)>();
                    var st = res.Starts[j] = new List<int>(); var ix = res.Index[j] = new List<int>(); var qq = res.Share[j] = new List<float>();
                    int seen = 0;
                    foreach (var m in lab.Matches(unit, true))
                    {
                        model.BeginMatch();
                        var inp = m.Inputs[m.Side];
                        var t = new Track();
                        t.Start(Situation.Relative(InputProfile.Symbol(inp[0]), m.Situations[0]), m.Situations[0]);
                        for (int f = 1; f < m.Frames; f++)
                        {
                            int sit = m.Situations[f];
                            t.See(sit);
                            model.Prepare(t, sit, m.Extra[f]);
                            int next = Situation.Relative(InputProfile.Symbol(inp[f]), sit);
                            model.BestTraced(t.Cur, next, out _);
                            bool trivial = next == t.Cur;
                            if (trivial) foreach (var (_, share) in model.Trace) if (share < 0.98f) { trivial = false; break; }
                            if (!trivial && seen++ % keepOneIn == 0)
                            {
                                st.Add(ix.Count);
                                foreach (var (index, share) in model.Trace) { ix.Add(index); qq.Add(share); }
                            }
                            model.Learn(t.Cur, next);
                            t.Advance(next);
                        }
                    }
                    st.Add(ix.Count);
                }
            });
            res.Count = res.Starts.Sum(s => (long)s.Count - 1);
            return res;
        }

        static (double[] logw, double ll) FitWeights(MixSamples d, int experts, bool[] active, double[] start, int iterations, int sources = 2)
        {
            int perExpert = sources * MixWeights.Buckets * 2, nw = experts * perExpert, jobs = d.Starts.Length;
            var logw = start != null ? (double[])start.Clone() : new double[nw];
            var on = new bool[nw];
            for (int i = 0; i < nw; i++) on[i] = active == null || active[i / perExpert];
            var mAdam = new double[nw]; var vAdam = new double[nw];
            var best = (double[])logw.Clone(); double bestLL = double.NegativeInfinity;
            const double lr = 0.15, b1 = 0.9, b2 = 0.999;
            for (int it = 1; it <= iterations + 1; it++)
            {
                var w = new double[nw];
                for (int i = 0; i < nw; i++) w[i] = on[i] ? Math.Exp(logw[i]) : 0;
                var grads = new double[jobs][];
                var lls = new double[jobs];
                Parallel.For(0, jobs, j =>
                {
                    var g = new double[nw];
                    var st = d.Starts[j]; var ix = d.Index[j]; var qq = d.Share[j];
                    double ll = 0;
                    for (int s = 0; s + 1 < st.Count; s++)
                    {
                        double z = 0, pz = 0;
                        for (int k = st[s]; k < st[s + 1]; k++) { double wk = ix[k] < 0 ? 1 : w[ix[k]]; z += wk; pz += wk * qq[k]; }
                        if (pz < 1e-6 * z) pz = 1e-6 * z;
                        ll += Math.Log(pz / z);
                        for (int k = st[s]; k < st[s + 1]; k++)
                            if (ix[k] >= 0) g[ix[k]] += w[ix[k]] * qq[k] / pz - w[ix[k]] / z;
                    }
                    grads[j] = g; lls[j] = ll;
                });
                double total = lls.Sum() / d.Count;
                if (total > bestLL) { bestLL = total; Array.Copy(logw, best, nw); }
                if (it > iterations) break;
                for (int i = 0; i < nw; i++)
                {
                    if (!on[i]) continue;
                    double g = 0;
                    for (int j = 0; j < jobs; j++) g += grads[j][i];
                    g /= d.Count;
                    mAdam[i] = b1 * mAdam[i] + (1 - b1) * g;
                    vAdam[i] = b2 * vAdam[i] + (1 - b2) * g * g;
                    double mh = mAdam[i] / (1 - Math.Pow(b1, it)), vh = vAdam[i] / (1 - Math.Pow(b2, it));
                    logw[i] = Math.Max(-12, Math.Min(12, logw[i] + lr * mh / (Math.Sqrt(vh) + 1e-9)));
                }
            }
            return (best, bestLL);
        }

        static MixWeights FitMixture(Lab lab, ExpertSet set, Action<string> log, int iterations = 120, int sources = 2)
        {
            var sw = Stopwatch.StartNew();
            var d = CollectMixSamples(lab, set, 1, sources);
            var (logw, ll) = FitWeights(d, set.Count, null, null, iterations, sources);
            var mix = new MixWeights(set.Count, sources);
            for (int i = 0; i < logw.Length; i++) mix.W[i] = Math.Exp(logw[i]);
            log($"  mixture fit: {d.Count:N0} informative frames, log-likelihood {ll:0.00000} per frame ({sw.Elapsed.TotalSeconds:0} s)");
            return mix;
        }

        public const string CandidateExperts =
            "cur+prev cur+prev+prev2 cur+run+prev+prev2 cur+run+prev+prun cur+run4+prev " +
            "cur+sit cur+actr+since cur+run+sit+since cur+run+prev+sit+since cur+actr+since+prev " +
            "cur+run+sit+can cur+run+prev+sit+can cur+can+since " +
            "cur+run+act+fd cur+act+fd cur+run+act+fd2 cur+run+prev+act+fd2 cur+actr+fd+since " +
            "cur+run+sit+oair cur+actr+oair+since cur+run+sit+proj cur+actr+proj+since " +
            "cur+run+sit+oatk cur+actr+oatk+since cur+run+sit+ocls cur+run+sit+meter cur+run+sit+corner " +
            "cur+actr+fd+oair+oatk+proj cur+run4+actr+fd2+oatk cur+run+sit+oair+proj+oatk cur+run+prev+sit+oair+proj+oatk";

        static void StageSelect(Lab lab, string arg, Action<string> Out, Action<string> Log)
        {
            const int thin = 6;
            var set = new ExpertSet(ExpertSet.GameLevels + " " + (arg ?? CandidateExperts));
            var sw = Stopwatch.StartNew();
            var d = CollectMixSamples(lab, set, thin);
            lab.Forget(set);
            Log($"  select: {d.Count:N0} samples, {set.Count} experts ({sw.Elapsed.TotalSeconds:0} s)");
            var active = new bool[set.Count];
            for (int i = 0; i < 5; i++) active[i] = true;
            var (logw, ll) = FitWeights(d, set.Count, active, null, 80);
            Out("| Step | Context added | Log-likelihood per informative frame | Gain |");
            Out("|---|---|---|---|");
            Out($"| 0 | (the game's five levels) | {ll:0.00000} | |");
            for (int step = 1; step <= 14; step++)
            {
                int bestE = -1; double bestLL = ll;
                var tried = new List<(string, double)>();
                for (int e = 5; e < set.Count; e++)
                {
                    if (active[e]) continue;
                    var a = (bool[])active.Clone(); a[e] = true;
                    var (_, l) = FitWeights(d, set.Count, a, logw, 12);
                    tried.Add((set.Names[e], l));
                    if (l > bestLL) { bestLL = l; bestE = e; }
                }
                if (bestE < 0) break;
                active[bestE] = true;
                var (lw, l2) = FitWeights(d, set.Count, active, logw, 50);
                Out($"| {step} | {set.Names[bestE]} | {l2:0.00000} | {l2 - ll:+0.00000} |");
                Log("    " + string.Join("  ", tried.OrderByDescending(x => x.Item2).Take(6).Select(x => $"{x.Item1} {x.Item2:0.00000}")) + $"  ({sw.Elapsed.TotalSeconds:0} s)");
                if (l2 - ll < 0.0002) break;
                logw = lw; ll = l2;
            }
            Out("Selected: `" + string.Join(" ", Enumerable.Range(0, set.Count).Where(e => active[e]).Select(e => set.Names[e])) + "`");
        }

        static int Explore(string stage, string arg, List<string> players, List<string> pool, List<int> characters,
                       Dictionary<string, List<Match>> trainSet, Dictionary<string, List<Match>> testSet,
                       Dictionary<string, Dictionary<int, InputProfile>> playerProfiles, Dictionary<string, InputProfile> characterProfiles,
                       Dictionary<string, InputProfile[]> groupsOf, ProfileOptions opt, int train, int test, int seed, int frameDelay, string output)
        {
            if (Situation.Scheme != 2 && Situation.Scheme != 4) { Console.Error.WriteLine("--explore needs situation scheme 2 or 4 (byte-sized codes)"); return 2; }
            if (train <= Lab.DevTrain) { Console.Error.WriteLine("--explore needs more than 16 training matches"); return 2; }
            if (pool.Count < 2) { Console.Error.WriteLine("--explore needs a character pool of at least 2 players (--character-pool)"); return 2; }
            var lab = new Lab
            {
                Players = players,
                Pool = pool,
                Characters = characters,
                TrainSet = trainSet,
                TestSet = testSet,
                PlayerProfiles = playerProfiles,
                CharacterProfiles = characterProfiles,
                GroupsOf = groupsOf,
                Opt = opt,
                Train = train,
                Test = test,
                Seed = seed,
                Poor = NetworkCondition.RelayPresets(frameDelay).First(n => n.Name == "POOR"),
            };
            var sb = new StringBuilder();
            var sw = Stopwatch.StartNew();
            void Out(string s) { Console.WriteLine(s); sb.AppendLine(s); }
            void Log(string s) => Console.Error.WriteLine(s);
            Out($"<!-- explore {stage} {arg}: characters {string.Join(",", characters.Select(c => DFIR.Core.Sim.Characters.Get(c).Name))}, {players.Count} players, pool {pool.Count}, train {train}, test {test}, seed {seed} -->");
            var game = new Variant { Name = "game levels (chain)", Set = new ExpertSet(ExpertSet.GameLevels) };

            switch (stage)
            {
                case "check": StageCheck(lab, game, Out); break;
                case "features": StageFeatures(lab, game, arg, Out, Log); break;
                case "lm": StageMixture(lab, game, arg, Out, Log); break;
                case "select": StageSelect(lab, arg, Out, Log); break;
                case "gate": StageGate(lab, game, arg, Out, Log); break;
                case "ceiling": StageCeiling(lab, game, arg, Out, Log); break;
                case "final": StageFinal(lab, game, arg, frameDelay, Out, Log); break;
                case "cost": StageCost(lab, game, arg, Out, Log); break;
                case "emu": StageEmulate(lab, game, arg, true, Out, Log); break;
                case "emu-test": StageEmulate(lab, game, arg, false, Out, Log); break;
                default: Console.Error.WriteLine("unknown --explore stage " + stage); return 2;
            }
            Out($"<!-- {sw.Elapsed.TotalSeconds:0} s -->");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            File.AppendAllText(output, sb.ToString());
            return 0;
        }

        static void StageCheck(Lab lab, Variant game, Action<string> Out)
        {
            Out("| Check (POOR, test matches) | Rollbacks | Frames shown wrong | Wrong guesses | Desyncs |");
            Out("|---|---|---|---|---|");
            void Row(string name, Dictionary<string, RollbackStats> by)
            {
                var t = TotalOf(by);
                Out($"| {name} | {t.Rollbacks} | {t.WrongFramesShown} | {t.WrongGuesses} | {t.Desyncs} |");
            }
            Row("STANDARD, game emulator", EmulateAll(lab, _ => new StandardPredictor(), false, false));
            Row("STANDARD, lab emulator", EmulateAll(lab, _ => new StandardPredictor(), false, true));
            Row("PLAYER+CHARACTER (no groups), game predictor, game emulator", EmulateAll(lab, GameMaker(lab, true, false, false), false, false));
            Row("PLAYER+CHARACTER (no groups), game predictor, lab emulator", EmulateAll(lab, GameMaker(lab, true, false, false), false, true));
            Row("PLAYER+CHARACTER (no groups), lab predictor, lab emulator", EmulateAll(lab, LabMaker(lab, game, true, false), false, true));
            Row("NEW PLAYER (no groups), game predictor, game emulator", EmulateAll(lab, GameMaker(lab, false, false, false), false, false));
            Row("NEW PLAYER (no groups), lab predictor, lab emulator", EmulateAll(lab, LabMaker(lab, game, false, false), false, true));
            Row("PLAYER+CHARACTER (groups), game predictor, game emulator", EmulateAll(lab, GameMaker(lab, true, false, true), false, false));
            Row("NEW PLAYER (groups), game predictor, game emulator", EmulateAll(lab, GameMaker(lab, false, false, true), false, false));
        }

        static readonly (string name, string spec)[] FeatureSpecs =
        {
            ("+ prev2 (three inputs back)", ExpertSet.GameLevels + " cur+run+prev+prev2 cur+run+prev+prev2+sit"),
            ("+ previous run length", ExpertSet.GameLevels + " cur+run+prev+prun cur+run+prev+prun+sit"),
            ("+ just changed state (since)", ExpertSet.GameLevels + " cur+actr+since cur+run+sit+since cur+run+prev+sit+since"),
            ("+ situation without run", "cur cur+sit cur+run cur+run+sit cur+run+prev cur+run+prev+sit"),
            ("+ fine distance", ExpertSet.GameLevels + " cur+run+act+fd cur+run+prev+act+fd"),
            ("+ opponent in the air", ExpertSet.GameLevels + " cur+run+sit+oair cur+run+prev+sit+oair"),
            ("+ projectile coming", ExpertSet.GameLevels + " cur+run+sit+proj cur+run+prev+sit+proj"),
            ("+ opponent attack timing", ExpertSet.GameLevels + " cur+run+sit+oatk cur+run+prev+sit+oatk"),
            ("+ meter for super", ExpertSet.GameLevels + " cur+run+sit+meter cur+run+prev+sit+meter"),
            ("+ cornered", ExpertSet.GameLevels + " cur+run+sit+corner cur+run+prev+sit+corner"),
            ("+ can act exactly", ExpertSet.GameLevels + " cur+run+sit+can cur+run+prev+sit+can"),
        };

        static void StageFeatures(Lab lab, Variant game, string arg, Action<string> Out, Action<string> Log)
        {
            var specs = FeatureSpecs.ToList();
            if (arg != null) specs = arg.Split(';').Select(a => (a.Split('=')[0].Trim(), a.Split('=')[1].Trim().Replace("GAME", ExpertSet.GameLevels))).ToList();
            var baseKnown = ProxyAll(lab, game, true, true);
            var baseNew = ProxyAll(lab, game, false, true);
            var tk = TotalOf(baseKnown); var tn = TotalOf(baseNew);
            Out("| Contexts (Witten-Bell chain) | Known: mistakes/min | vs game | better/worse | p | missed / phantom / wrong | New: mistakes/min | vs game | better/worse | p |");
            Out("|---|---|---|---|---|---|---|---|---|---|");
            Out($"| STANDARD (input changes) | {Fx(tk.PerMinute(tk.Changes))} | | | | | {Fx(tn.PerMinute(tn.Changes))} | | | |");
            Out($"| game levels | {Fx(tk.PerMinute(tk.Errors))} | | | | {Fx(tk.PerMinute(tk.Missed))} / {Fx(tk.PerMinute(tk.Phantom))} / {Fx(tk.PerMinute(tk.Wrong))} | {Fx(tn.PerMinute(tn.Errors))} | | | |");
            foreach (var (name, spec) in specs)
            {
                var v = new Variant { Name = name, Set = new ExpertSet(spec) };
                var k = ProxyAll(lab, v, true, true);
                var n = ProxyAll(lab, v, false, true);
                var a = TotalOf(k); var b = TotalOf(n);
                Out($"| {name} | {Fx(a.PerMinute(a.Errors))} | {Pc(a.Errors, tk.Errors)} | {Paired(lab, p => k[p].PerMinute(k[p].Errors), p => baseKnown[p].PerMinute(baseKnown[p].Errors))} | " +
                    $"{Fx(a.PerMinute(a.Missed))} / {Fx(a.PerMinute(a.Phantom))} / {Fx(a.PerMinute(a.Wrong))} | " +
                    $"{Fx(b.PerMinute(b.Errors))} | {Pc(b.Errors, tn.Errors)} | {Paired(lab, p => n[p].PerMinute(n[p].Errors), p => baseNew[p].PerMinute(baseNew[p].Errors))} |");
                lab.Forget(v.Set);
                Log("  " + name);
            }
        }

        public const string RichLevels = ExpertSet.GameLevels +
            " cur+sit cur+actr+since cur+run+sit+since cur+run+prev+prev2 cur+run+act+fd cur+run+sit+oair cur+run+sit+proj" +
            " cur+run+sit+oatk cur+run+sit+can cur+run+prev+sit+can cur+run+prev+sit+since";

        static void ProxyHeader(Action<string> Out)
        {
            Out("| Model | Known: mistakes/min | vs game | better/worse | p | missed / phantom / wrong | New: mistakes/min | vs game | better/worse | p | missed / phantom / wrong |");
            Out("|---|---|---|---|---|---|---|---|---|---|---|");
        }

        static void ProxyRow(Lab lab, Variant v, Dictionary<string, ProxyResult> baseKnown, Dictionary<string, ProxyResult> baseNew, Action<string> Out, bool dev = true)
        {
            var k = ProxyAll(lab, v, true, dev);
            var n = ProxyAll(lab, v, false, dev);
            var a = TotalOf(k); var b = TotalOf(n);
            string Types(ProxyResult r) => $"{Fx(r.PerMinute(r.Missed))} / {Fx(r.PerMinute(r.Phantom))} / {Fx(r.PerMinute(r.Wrong))}";
            if (baseKnown == null)
                Out($"| {v.Name} | {Fx(a.PerMinute(a.Errors))} | | | | {Types(a)} | {Fx(b.PerMinute(b.Errors))} | | | | {Types(b)} |");
            else
                Out($"| {v.Name} | {Fx(a.PerMinute(a.Errors))} | {Pc(a.Errors, TotalOf(baseKnown).Errors)} | {Paired(lab, p => k[p].PerMinute(k[p].Errors), p => baseKnown[p].PerMinute(baseKnown[p].Errors))} | {Types(a)} | " +
                    $"{Fx(b.PerMinute(b.Errors))} | {Pc(b.Errors, TotalOf(baseNew).Errors)} | {Paired(lab, p => n[p].PerMinute(n[p].Errors), p => baseNew[p].PerMinute(baseNew[p].Errors))} | {Types(b)} |");
        }

        static void StageMixture(Lab lab, Variant game, string arg, Action<string> Out, Action<string> Log)
        {
            var baseKnown = ProxyAll(lab, game, true, true);
            var baseNew = ProxyAll(lab, game, false, true);
            ProxyHeader(Out);
            ProxyRow(lab, game, null, null, Out);
            var sets = new List<(string name, string spec)> { ("game levels", ExpertSet.GameLevels), ("rich", RichLevels) };
            if (arg != null) sets = arg.Split(';').Select(a => (a.Split('=')[0].Trim(), a.Split('=')[1].Trim().Replace("GAME", ExpertSet.GameLevels).Replace("RICH", RichLevels).Replace("SEL", SelectedLevels))).ToList();
            foreach (var (name, spec) in sets)
            {
                var set = new ExpertSet(spec);
                if (spec != ExpertSet.GameLevels) ProxyRow(lab, new Variant { Name = name + " (chain)", Set = set }, baseKnown, baseNew, Out);
                var mix = FitMixture(lab, set, Log);
                var v = new Variant { Name = name + " (learned mixture)", Set = set, Mix = mix };
                ProxyRow(lab, v, baseKnown, baseNew, Out);
                if (spec != ExpertSet.GameLevels)
                {
                    foreach (double rate in new[] { 0.1, 0.2, 0.4 })
                        ProxyRow(lab, v.With($"{name} (learned mixture), in-match weight adaptation {Fx(rate, "0.00")}", x => x.AdaptRate = rate), baseKnown, baseNew, Out);
                    var mix3 = FitMixture(lab, set, Log, 120, 3);
                    var v3 = new Variant { Name = name + " (learned mixture, this match as its own source)", Set = set, Mix = mix3 };
                    ProxyRow(lab, v3, baseKnown, baseNew, Out);
                    ProxyRow(lab, v3.With(v3.Name + ", adaptation 0.20", x => x.AdaptRate = 0.2), baseKnown, baseNew, Out);
                }
                lab.Forget(set);
            }
        }

        static void EmuHeader(Action<string> Out)
        {
            Out("| Model | Known: frames shown wrong/min | vs game | better/worse | p | rollbacks/min | missed / phantom / wrong | ghost hits/min | New: frames shown wrong/min | vs game | better/worse | p | rollbacks/min | missed / phantom / wrong | ghost hits/min |");
            Out("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        }

        static string EmuCells(Lab lab, Dictionary<string, RollbackStats> by, Dictionary<string, RollbackStats> baseline)
        {
            var t = TotalOf(by);
            string Types = string.Join(" / ", Enumerable.Range(0, RollbackStats.ErrorTypes).Select(k => Fx(t.PerMinute(t.RollbacksByType[k]))));
            string cmp = baseline == null ? " | | " : $"{Pc(t.WrongFramesShown, TotalOf(baseline).WrongFramesShown)} | {Paired(lab, p => by[p].WrongFramesShownPerMinute, p => baseline[p].WrongFramesShownPerMinute)}";
            return $"{Fx(t.WrongFramesShownPerMinute)} | {cmp} | {Fx(t.RollbacksPerMinute)} | {Types} | {Fx(t.GhostHitsPerMinute, "0.00")}";
        }

        static (Dictionary<string, RollbackStats> known, Dictionary<string, RollbackStats> fresh) EmuRow(
            Lab lab, string name, Func<bool, Func<string, IInputPredictor>> maker, bool dev,
            (Dictionary<string, RollbackStats> known, Dictionary<string, RollbackStats> fresh)? baseline, Action<string> Out, bool labEmu = true)
        {
            var k = EmulateAll(lab, maker(true), dev, labEmu);
            var n = EmulateAll(lab, maker(false), dev, labEmu);
            Out($"| {name} | {EmuCells(lab, k, baseline?.known)} | {EmuCells(lab, n, baseline?.fresh)} |");
            int desyncs = TotalOf(k).Desyncs + TotalOf(n).Desyncs;
            if (desyncs > 0) Out($"** {desyncs} DESYNCS in {name} **");
            return (k, n);
        }

        static void StageEmulate(Lab lab, Variant game, string arg, bool dev, Action<string> Out, Action<string> Log)
        {
            Out(dev ? "Development matches (profiles from 16 training matches, measured on the other 4), POOR." : "Test matches (profiles from 20 training matches), POOR.");
            EmuHeader(Out);
            var std = EmuRow(lab, "STANDARD", _ => (u => new StandardPredictor()), dev, null, Out);
            var b = EmuRow(lab, "game: PLAYER+CHARACTER / NEW PLAYER", known => GameMaker(lab, known, dev, true), dev, null, Out, false);
            EmuRow(lab, "game, no character groups", known => GameMaker(lab, known, dev, false), dev, b, Out, false);
            var sets = new List<(string name, string spec)> { ("game levels", ExpertSet.GameLevels), ("rich", RichLevels) };
            if (arg != null) sets = arg.Split(';').Select(a => (a.Split('=')[0].Trim(), a.Split('=')[1].Trim().Replace("GAME", ExpertSet.GameLevels).Replace("RICH", RichLevels).Replace("SEL", SelectedLevels))).ToList();
            foreach (var (name, spec) in sets)
            {
                var set = new ExpertSet(spec);
                var mix = FitMixture(lab, set, Log);
                var v = new Variant { Name = name + " (learned mixture)", Set = set, Mix = mix };
                EmuRow(lab, v.Name, known => LabMaker(lab, v, known, dev), dev, b, Out);
                foreach (int bias in new[] { 70, 85, 120, 150 })
                {
                    var vb = v.With($"{name} (learned mixture), change bias {bias}", x => x.ChangeBias = bias);
                    EmuRow(lab, vb.Name, known => LabMaker(lab, vb, known, dev), dev, b, Out);
                }
                lab.Forget(set);
            }
        }

        public const string SelectedLevels =
            "cur cur+run cur+run+sit cur+run+prev cur+run+prev+sit cur+run+prev+prev2 cur+run+sit+since cur+run+prev+sit+since " +
            "cur+actr+since+prev cur+run+prev+sit+can cur+run+act+fd2 cur+actr+fd+since cur+actr+oair+since cur+actr+fd+oair+oatk+proj cur+run4+actr+fd2+oatk";

        static readonly System.Reflection.MethodInfo cloneMethod =
            typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        static readonly System.Reflection.FieldInfo personaQueue =
            typeof(DFIR.Core.AI.PersonaAi).GetField("queue", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        static readonly System.Reflection.FieldInfo personaRng =
            typeof(DFIR.Core.AI.PersonaAi).GetField("rng", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        static void StageCeiling(Lab lab, Variant game, string arg, Action<string> Out, Action<string> Log)
        {
            const int samples = 32;
            var personas = lab.Players.Where(p => CreateAi(p) is DFIR.Core.AI.PersonaAi).ToList();
            var units = personas.SelectMany(p => lab.Units(p).Select(u => (p, u))).ToArray();
            var res = new ProxyResult[units.Length];
            int mismatched = 0;
            Parallel.For(0, units.Length, i =>
            {
                var r = new ProxyResult();
                var tally = new Dictionary<int, int>();
                foreach (var m in lab.Matches(units[i].u, true))
                {
                    var g = FightGame.Create(m.Settings);
                    var ais = new DFIR.Core.AI.IFighterAI[2];
                    ais[m.Side] = CreateAi(units[i].p);
                    ais[1 - m.Side] = CreateAi(m.Opponent);
                    ais[0].Reset(0, m.Seed);
                    ais[1].Reset(1, m.Seed);
                    var me = (DFIR.Core.AI.PersonaAi)ais[m.Side];
                    uint rng = (uint)m.Seed * 747796405u + 2891336453u;
                    var s = g.State;
                    int f = 0, cur = -1;
                    while (!g.IsFinished)
                    {
                        tally.Clear();
                        for (int k = 0; k < samples; k++)
                        {
                            var copy = (DFIR.Core.AI.PersonaAi)cloneMethod.Invoke(me, null);
                            personaQueue.SetValue(copy, ((ushort[])personaQueue.GetValue(me)).Clone());
                            rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                            personaRng.SetValue(copy, rng == 0 ? 1u : rng);
                            int sym = InputProfile.Symbol(copy.Decide(s));
                            tally[sym] = tally.TryGetValue(sym, out int c) ? c + 1 : 1;
                        }
                        ushort a = (ushort)InputProfile.Symbol(ais[0].Decide(s));
                        ushort b = (ushort)InputProfile.Symbol(ais[1].Decide(s));
                        int real = m.Side == 0 ? a : b;
                        if (real != m.Inputs[m.Side][f]) System.Threading.Interlocked.Increment(ref mismatched);
                        if (cur >= 0)
                        {
                            int guess = cur, best = tally.TryGetValue(cur, out int cc) ? cc : 0;
                            foreach (var kv in tally) if (kv.Value > best) { best = kv.Value; guess = kv.Key; }
                            r.Frames++;
                            if (real != cur) r.Changes++;
                            if (guess != real)
                            {
                                r.Errors++;
                                if (guess == cur) r.Missed++; else if (real == cur) r.Phantom++; else r.Wrong++;
                            }
                        }
                        cur = real;
                        g.Step(a, b);
                        f++;
                    }
                }
                res[i] = r;
            });
            var ceiling = new ProxyResult();
            foreach (var r in res) ceiling.Add(r);
            if (mismatched > 0) Out($"** the replays did not reproduce the recorded inputs on {mismatched} frames **");

            ProxyResult Sub(Dictionary<string, ProxyResult> by) { var t = new ProxyResult(); foreach (var p in personas) t.Add(by[p]); return t; }
            string Types(ProxyResult r) => $"{Fx(r.PerMinute(r.Missed))} / {Fx(r.PerMinute(r.Phantom))} / {Fx(r.PerMinute(r.Wrong))}";
            var gk = Sub(ProxyAll(lab, game, true, true));
            var gn = Sub(ProxyAll(lab, game, false, true));
            Out($"One-frame-ahead mistakes per minute on the development matches, {personas.Count} persona players (hand-made and generated; the other test players are not PersonaAi).");
            Out("");
            Out("| Predictor | Mistakes/min | Share of STANDARD's | missed / phantom / wrong |");
            Out("|---|---|---|---|");
            Out($"| STANDARD (every input change) | {Fx(gk.PerMinute(gk.Changes))} | 100% | |");
            Out($"| game, NEW PLAYER | {Fx(gn.PerMinute(gn.Errors))} | {Fx(100.0 * gn.Errors / gn.Changes, "0")}% | {Types(gn)} |");
            Out($"| game, PLAYER+CHARACTER (no groups) | {Fx(gk.PerMinute(gk.Errors))} | {Fx(100.0 * gk.Errors / gk.Changes, "0")}% | {Types(gk)} |");
            foreach (var spec in (arg ?? "SEL").Split(';'))
            {
                var set = new ExpertSet(spec.Replace("GAME", ExpertSet.GameLevels).Replace("RICH", RichLevels).Replace("SEL", SelectedLevels));
                var mix = FitMixture(lab, set, Log);
                var v = new Variant { Name = spec, Set = set, Mix = mix, AdaptRate = 0.2 };
                var k = Sub(ProxyAll(lab, v, true, true));
                var n = Sub(ProxyAll(lab, v, false, true));
                Out($"| learned mixture ({spec}), new player | {Fx(n.PerMinute(n.Errors))} | {Fx(100.0 * n.Errors / n.Changes, "0")}% | {Types(n)} |");
                Out($"| learned mixture ({spec}), known player | {Fx(k.PerMinute(k.Errors))} | {Fx(100.0 * k.Errors / k.Changes, "0")}% | {Types(k)} |");
                lab.Forget(set);
            }
            Out($"| **Best possible** (knows the AI's code and memory, not its dice) | {Fx(ceiling.PerMinute(ceiling.Errors))} | {Fx(100.0 * ceiling.Errors / ceiling.Changes, "0")}% | {Types(ceiling)} |");
        }

        static long[] TimeOneThread(Lab lab, Func<string, IInputPredictor> make, NetworkCondition net, bool labEmulator)
        {
            var units = lab.Players.SelectMany(p => lab.Units(p)).ToArray();
            long[] Run(string unit)
            {
                var m = lab.TestSet[unit][0];
                var pred = new TimedPredictor(make(unit));
                var arrival = RollbackEmulator.NetworkArrivals(m.Frames, net, m.Seed);
                RollbackEmulator.Run(m.Settings, m.Inputs, m.Frames, m.Side, pred, arrival, labEmulator ? Feat.Of : null);
                return new[] { pred.Ticks, pred.Calls };
            }
            Run(units[0]);
            var total = new long[2];
            foreach (var u in units) { var t = Run(u); total[0] += t[0]; total[1] += t[1]; }
            return total;
        }

        static Dictionary<string, RollbackStats> EmulateUnits(Lab lab, Func<string, IInputPredictor> make, NetworkCondition net, bool labEmulator)
        {
            var units = lab.Players.SelectMany(p => lab.Units(p)).ToArray();
            var res = new RollbackStats[units.Length];
            Parallel.For(0, units.Length, i =>
            {
                var t = new RollbackStats();
                foreach (var m in lab.TestSet[units[i]])
                {
                    var arrival = RollbackEmulator.NetworkArrivals(m.Frames, net, m.Seed);
                    var pred = make(units[i]);
                    t.Add(RollbackEmulator.Run(m.Settings, m.Inputs, m.Frames, m.Side, pred, arrival, labEmulator ? Feat.Of : null));
                }
                res[i] = t;
            });
            var by = new Dictionary<string, RollbackStats>();
            for (int i = 0; i < units.Length; i++) by[units[i]] = res[i];
            return by;
        }

        static Dictionary<string, RollbackStats> ByPlayer(Lab lab, Dictionary<string, RollbackStats> units, int character = -1)
        {
            var by = lab.Players.ToDictionary(p => p, _ => new RollbackStats());
            foreach (var p in lab.Players)
                foreach (int c in lab.Characters)
                    if (character < 0 || c == character) by[p].Add(units[lab.Unit(p, c)]);
            return by;
        }

        static void StageFinal(Lab lab, Variant game, string arg, int frameDelay, Action<string> Out, Action<string> Log)
        {
            var set = new ExpertSet(SelectedLevels);
            var gameSet = new ExpertSet(ExpertSet.GameLevels);
            var mixGame = FitMixture(lab, gameSet, Log);
            var mixSel = FitMixture(lab, set, Log);
            var vGame = new Variant { Name = "learned mixture, the game's five contexts", Set = gameSet, Mix = mixGame };
            var vSel = new Variant { Name = "learned mixture, 15 contexts", Set = set, Mix = mixSel };
            var vFull = vSel.With("learned mixture, 15 contexts, in-match weight adaptation (candidate)", x => x.AdaptRate = 0.2);
            var presets = NetworkCondition.RelayPresets(frameDelay);
            string CharName(int c) => DFIR.Core.Sim.Characters.Get(c).Name;

            var results = new Dictionary<(string net, string model, bool known), Dictionary<string, RollbackStats>>();
            void Run(NetworkCondition net, string model, Func<bool, Func<string, IInputPredictor>> maker, bool labEmu)
            {
                foreach (bool known in new[] { true, false })
                {
                    results[(net.Name, model, known)] = EmulateUnits(lab, maker(known), net, labEmu);
                    int d = results[(net.Name, model, known)].Values.Sum(x => x.Desyncs);
                    if (d > 0) Out($"** {d} DESYNCS: {model} on {net.Name} **");
                }
                Log($"  {net.Name}: {model}");
            }
            const string Std = "STANDARD", Game = "game predictor";
            foreach (var net in presets)
            {
                Run(net, Std, _ => (u => new StandardPredictor()), false);
                Run(net, Game, known => GameMaker(lab, known, false, true), false);
                Run(net, vFull.Name, known => LabMaker(lab, vFull, known, false), true);
                if (net.Name == "POOR")
                {
                    Run(net, vGame.Name, known => LabMaker(lab, vGame, known, false), true);
                    Run(net, vSel.Name, known => LabMaker(lab, vSel, known, false), true);
                }
            }

            string Cells(string net, string model, bool known, int character = -1)
            {
                var by = ByPlayer(lab, results[(net, model, known)], character);
                var std = TotalOf(ByPlayer(lab, results[(net, Std, known)], character));
                var t = TotalOf(by);
                if (model == Std) return $"{Fx(t.WrongFramesShownPerMinute)} | | | | {Fx(t.RollbacksPerMinute)} | {Fx(t.GhostHitsPerMinute, "0.00")}";
                string vsGame = " | ";
                if (model != Game)
                {
                    var g = ByPlayer(lab, results[(net, Game, known)], character);
                    var ci = Stats.Bootstrap(lab.Players, ps => (ps.Sum(p => (double)by[p].WrongFramesShown) / Math.Max(1, ps.Sum(p => (double)g[p].WrongFramesShown)) - 1) * 100, seed: lab.Seed);
                    vsGame = $"{Pc(t.WrongFramesShown, TotalOf(g).WrongFramesShown)} [{Fx(ci.lo)}, {Fx(ci.hi)}] | {Paired(lab, p => by[p].WrongFramesShownPerMinute, p => g[p].WrongFramesShownPerMinute)}";
                }
                return $"{Fx(t.WrongFramesShownPerMinute)} | {Pc(t.WrongFramesShown, std.WrongFramesShown)} | {vsGame} | {Fx(t.RollbacksPerMinute)} | {Fx(t.GhostHitsPerMinute, "0.00")}";
            }
            const string Head = "Frames shown wrong/min | vs STANDARD | vs game predictor [95% CI] | players better/worse | p | rollbacks/min | ghost hits/min";
            const string Sep = "---|---|---|---|---|---|---";

            foreach (bool known in new[] { true, false })
            {
                Out("");
                Out($"### POOR network, test matches: {(known ? "known players (20 earlier matches)" : "new players (no earlier matches)")}");
                Out("");
                Out("| Predictor | " + Head + " |");
                Out("|---|" + Sep + "|");
                foreach (var model in new[] { Std, Game, vGame.Name, vSel.Name, vFull.Name })
                    Out($"| {model} | {Cells("POOR", model, known)} |");
            }
            Out("");
            Out("### Types of wrong guess (POOR, rollbacks per minute: missed / phantom / wrong change)");
            Out("");
            Out("| Predictor | Known players | New players |");
            Out("|---|---|---|");
            foreach (var model in new[] { Std, Game, vFull.Name })
            {
                string K(bool known) { var t = TotalOf(ByPlayer(lab, results[("POOR", model, known)])); return string.Join(" / ", Enumerable.Range(0, RollbackStats.ErrorTypes).Select(k => Fx(t.PerMinute(t.RollbacksByType[k])))); }
                Out($"| {model} | {K(true)} | {K(false)} |");
            }
            Out("");
            Out("### Network conditions (candidate against the game predictor)");
            Out("");
            Out("| Network | Players | " + Head + " |");
            Out("|---|---|" + Sep + "|");
            foreach (var net in presets)
                foreach (bool known in new[] { true, false })
                    Out($"| {net} | {(known ? "known" : "new")} | {Cells(net.Name, vFull.Name, known)} |");
            Out("");
            Out("### Characters (POOR; candidate against the game predictor)");
            Out("");
            Out("| Character | Players | " + Head + " |");
            Out("|---|---|" + Sep + "|");
            foreach (int c in lab.Characters)
                foreach (bool known in new[] { true, false })
                    Out($"| {CharName(c)} | {(known ? "known" : "new")} | {Cells("POOR", vFull.Name, known, c)} |");
            Out("");
            Out("### Every player (POOR, frames shown wrong per minute)");
            Out("");
            Out("| Player | STANDARD | Known: game | Known: candidate | change | New: game | New: candidate | change |");
            Out("|---|---|---|---|---|---|---|---|");
            foreach (var p in lab.Players)
            {
                double V(string model, bool known) => ByPlayer(lab, results[("POOR", model, known)])[p].WrongFramesShownPerMinute;
                Out($"| {p} | {Fx(V(Std, true))} | {Fx(V(Game, true))} | {Fx(V(vFull.Name, true))} | {Pc(V(vFull.Name, true), V(Game, true))} | {Fx(V(Game, false))} | {Fx(V(vFull.Name, false))} | {Pc(V(vFull.Name, false), V(Game, false))} |");
            }
        }

        static void StageCost(Lab lab, Variant game, string arg, Action<string> Out, Action<string> Log)
        {
            var set = new ExpertSet(SelectedLevels);
            var gameSet = new ExpertSet(ExpertSet.GameLevels);
            var mixSel = FitMixture(lab, set, Log);
            var vFull = new Variant { Name = "candidate (learned mixture, 15 contexts, adaptation)", Set = set, Mix = mixSel, AdaptRate = 0.2 };
            var units = lab.Players.SelectMany(p => lab.Units(p)).ToList();
            Parallel.ForEach(units, u => { lab.Own(set, u, lab.Train); lab.Own(gameSet, u, lab.Train); });
            foreach (int c in lab.Characters) { lab.PoolTable(set, c); lab.PoolTable(gameSet, c); }
            Out("| Predictor | Known player: µs per guess | New player: µs per guess | Player table (average) | Character table (average) |");
            Out("|---|---|---|---|---|");
            void Row(string name, Func<bool, Func<string, IInputPredictor>> maker, bool labEmu, string playerSize, string charSize)
            {
                var tk = TimeOneThread(lab, maker(true), lab.Poor, labEmu);
                var tn = TimeOneThread(lab, maker(false), lab.Poor, labEmu);
                double us(long[] t) => t[1] == 0 ? 0 : t[0] * 1e6 / Stopwatch.Frequency / t[1];
                Out($"| {name} | {Fx(us(tk), "0.00")} | {Fx(us(tn), "0.00")} | {playerSize} | {charSize} |");
            }
            string Kb(double b) => Fx(b / 1024, "0") + " KB";
            Row("STANDARD", _ => (u => new StandardPredictor()), false, "-", "-");
            Row("game predictor (InputProfile file size)", known => GameMaker(lab, known, false, true), false,
                Kb(units.Average(u => (double)lab.PlayerProfiles[u][lab.Train].ToBytes().Length)), Kb(units.Average(u => (double)lab.CharacterProfiles[u].ToBytes().Length)));
            Row("game's five contexts as lab tables (same size estimate as below)", known => LabMaker(lab, game, known, false), true,
                Kb(units.Average(u => (double)lab.Own(gameSet, u, lab.Train).ApproxBytes())), Kb(lab.Characters.Average(c => (double)lab.PoolTable(gameSet, c).ApproxBytes())));
            Row(vFull.Name, known => LabMaker(lab, vFull, known, false), true,
                Kb(units.Average(u => (double)lab.Own(set, u, lab.Train).ApproxBytes())), Kb(lab.Characters.Average(c => (double)lab.PoolTable(set, c).ApproxBytes())));
        }

        static GateWeights FitGate(Lab lab, ExpertSet set, MixWeights mix, Action<string> log, int iterations = 200)
        {
            var sw = Stopwatch.StartNew();
            var units = lab.Characters.SelectMany(ch => lab.Pool.Select(q => lab.Unit(q, ch))).ToArray();
            int jobs = units.Length * 2;
            var starts = new List<int>[jobs]; var index = new List<int>[jobs]; var value = new List<float>[jobs]; var weight = new List<float>[jobs];
            Parallel.For(0, units.Length, new ParallelOptions { MaxDegreeOfParallelism = 12 }, u =>
            {
                string unit = units[u];
                string q = unit.Substring(0, unit.IndexOf('@'));
                int ch = lab.CharOf(unit);
                var others = new LTable();
                foreach (var o in lab.Pool) if (o != q) others.Merge(lab.Own(set, lab.Unit(o, ch), lab.Train));
                for (int regime = 0; regime < 2; regime++)
                {
                    int j = u * 2 + regime;
                    var model = new LabModel(set, regime == 0 ? lab.Own(set, unit, Lab.DevTrain) : null, others, lab.Opt, mix, true) { TraceGate = true };
                    model.Trace = new List<(int, float)>();
                    var st = starts[j] = new List<int>(); var ix = index[j] = new List<int>(); var xx = value[j] = new List<float>(); var ww = weight[j] = new List<float>();
                    int trivialSeen = 0;
                    foreach (var m in lab.Matches(unit, true))
                    {
                        model.BeginMatch();
                        var inp = m.Inputs[m.Side];
                        var t = new Track();
                        t.Start(Situation.Relative(InputProfile.Symbol(inp[0]), m.Situations[0]), m.Situations[0]);
                        for (int f = 1; f < m.Frames; f++)
                        {
                            int sit = m.Situations[f];
                            t.See(sit);
                            model.Prepare(t, sit, m.Extra[f]);
                            int next = Situation.Relative(InputProfile.Symbol(inp[f]), sit);
                            model.BestTraced(t.Cur, next, out _);
                            bool trivial = next == t.Cur;
                            if (trivial) foreach (var (idx, x) in model.Trace) if (idx != -1 && x > -3.89f) { trivial = false; break; }   // stretch(0.02) = -3.89
                            float w = 1;
                            if (trivial) { if (trivialSeen++ % 16 != 0) w = 0; else w = 16; }
                            if (w > 0)
                            {
                                st.Add(ix.Count); ww.Add(w);
                                foreach (var (idx, x) in model.Trace) { ix.Add(idx); xx.Add(x); }
                            }
                            model.Learn(t.Cur, next);
                            t.Advance(next);
                        }
                    }
                    st.Add(ix.Count);
                }
            });
            double totalWeight = weight.Sum(w => w.Sum(x => (double)x));
            int nw = mix.W.Length;
            var gate = new GateWeights(nw);

            var par = new double[nw + 2]; par[1] = 1;
            var mA = new double[nw + 2]; var vA = new double[nw + 2];
            var best = (double[])par.Clone(); double bestLL = double.NegativeInfinity, firstLL = 0;
            const double lr = 0.03, b1 = 0.9, b2 = 0.999;
            for (int it = 1; it <= iterations + 1; it++)
            {
                var grads = new double[jobs][]; var lls = new double[jobs];
                Parallel.For(0, jobs, j =>
                {
                    var g = new double[nw + 2];
                    var st = starts[j]; var ix = index[j]; var xx = value[j]; var ww = weight[j];
                    double ll = 0;
                    for (int s = 0; s + 1 < st.Count; s++)
                    {
                        double logit = par[0], y = 0;
                        for (int k = st[s]; k < st[s + 1]; k++)
                        {
                            if (ix[k] == -1) y = xx[k];
                            else logit += par[ix[k] == -3 ? 1 : ix[k] + 2] * xx[k];
                        }
                        double pc = 1 / (1 + Math.Exp(-logit));
                        ll += ww[s] * Math.Log(Math.Max(1e-9, y > 0.5 ? pc : 1 - pc));
                        double e = ww[s] * (y - pc);
                        g[0] += e;
                        for (int k = st[s]; k < st[s + 1]; k++)
                            if (ix[k] != -1) g[ix[k] == -3 ? 1 : ix[k] + 2] += e * xx[k];
                    }
                    grads[j] = g; lls[j] = ll;
                });
                double total = lls.Sum() / totalWeight;
                if (it == 1) firstLL = total;
                if (total > bestLL) { bestLL = total; Array.Copy(par, best, par.Length); }
                if (it > iterations) break;
                for (int i = 0; i < par.Length; i++)
                {
                    double g = 0;
                    for (int j = 0; j < jobs; j++) g += grads[j][i];
                    g /= totalWeight;
                    mA[i] = b1 * mA[i] + (1 - b1) * g;
                    vA[i] = b2 * vA[i] + (1 - b2) * g * g;
                    double mh = mA[i] / (1 - Math.Pow(b1, it)), vh = vA[i] / (1 - Math.Pow(b2, it));
                    par[i] += lr * mh / (Math.Sqrt(vh) + 1e-9);
                }
            }
            gate.Bias = best[0]; gate.MixWeight = best[1];
            Array.Copy(best, 2, gate.V, 0, nw);
            log($"  gate fit: change log-likelihood per frame {firstLL:0.00000} (the mixture alone) -> {bestLL:0.00000}; bias {gate.Bias:0.00}, mixture weight {gate.MixWeight:0.00} ({sw.Elapsed.TotalSeconds:0} s)");
            return gate;
        }

        static void StageGate(Lab lab, Variant game, string arg, Action<string> Out, Action<string> Log)
        {
            var baseKnown = ProxyAll(lab, game, true, true);
            var baseNew = ProxyAll(lab, game, false, true);
            ProxyHeader(Out);
            ProxyRow(lab, game, null, null, Out);
            var set = new ExpertSet((arg ?? "SEL").Replace("GAME", ExpertSet.GameLevels).Replace("RICH", RichLevels).Replace("SEL", SelectedLevels));
            var mix = FitMixture(lab, set, Log);
            var v = new Variant { Name = "learned mixture", Set = set, Mix = mix, AdaptRate = 0.2 };
            ProxyRow(lab, v, baseKnown, baseNew, Out);
            var gate = FitGate(lab, set, mix, Log);
            var vg = v.With("learned mixture + change gate", x => x.Gate = gate);
            ProxyRow(lab, vg, baseKnown, baseNew, Out);
            foreach (int bias in new[] { 80, 125 })
                ProxyRow(lab, vg.With($"learned mixture + change gate, change bias {bias}", x => x.ChangeBias = bias), baseKnown, baseNew, Out);
            Out("");
            EmuHeader(Out);
            var b = EmuRow(lab, "game: PLAYER+CHARACTER / NEW PLAYER", known => GameMaker(lab, known, true, true), true, null, Out, false);
            EmuRow(lab, v.Name, known => LabMaker(lab, v, known, true), true, b, Out);
            EmuRow(lab, vg.Name, known => LabMaker(lab, vg, known, true), true, b, Out);
        }
    }
}
