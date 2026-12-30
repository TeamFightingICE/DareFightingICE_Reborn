// Evaluation.cs

using System;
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
    static partial class Program
    {
        sealed class TimedPredictor : IInputPredictor
        {
            readonly IInputPredictor inner;
            public long Ticks, Calls;
            public TimedPredictor(IInputPredictor inner) { this.inner = inner; }
            public string Name => inner.Name;
            public void BeginMatch() => inner.BeginMatch();
            public ushort Predict(IRemoteHistory h, int frame)
            {
                long t0 = Stopwatch.GetTimestamp();
                ushort r = inner.Predict(h, frame);
                Ticks += Stopwatch.GetTimestamp() - t0;
                Calls++;
                return r;
            }
        }
        sealed class RecordingPredictor : IInputPredictor
        {
            readonly IInputPredictor inner;
            readonly List<long> perCall;
            public RecordingPredictor(IInputPredictor inner, List<long> perCall) { this.inner = inner; this.perCall = perCall; }
            public string Name => inner.Name;
            public void BeginMatch() => inner.BeginMatch();
            public ushort Predict(IRemoteHistory h, int frame)
            {
                long t0 = Stopwatch.GetTimestamp();
                ushort r = inner.Predict(h, frame);
                perCall.Add(Stopwatch.GetTimestamp() - t0);
                return r;
            }
        }

        sealed class EvalCondition
        {
            public string Name;
            public NetworkCondition Net;
            public int Lag;
            public int[] Arrivals(Match m) => Net != null ? RollbackEmulator.NetworkArrivals(m.Frames, Net, m.Seed) : RollbackEmulator.Arrivals(m.Frames, Lag, 0, m.Seed);
        }

        const string NewPlayer = "NEW PLAYER (PLAYER+CHARACTER, no own data)";
        const string GruKnown = "GRU", GruNew = "GRU, NEW PLAYER";
        const string HybridKnown = "GRU + FALLBACK (hybrid)", HybridNew = "GRU + FALLBACK, NEW PLAYER";
        const string HedgeKnown = "HEDGE (mixture)", HedgeNew = "HEDGE, NEW PLAYER", Knn = "KNN";
        static string[] EvalPredictors =
            { "STANDARD", "MARKOV1", "MARKOV2", "MARKOV+RUN", "KNN", "CHARACTER", "PLAYER", "PLAYER+CHARACTER", NewPlayer,
              GruKnown, GruNew, HybridKnown, HybridNew, HedgeKnown, HedgeNew };
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<KnnIndex>> knnIndex =
            new System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<KnnIndex>>();

        static readonly Dictionary<int, GruModel> gruAll = new Dictionary<int, GruModel>(), gruPop = new Dictionary<int, GruModel>();
        static readonly Dictionary<string, int> gruPlayerIndex = new Dictionary<string, int>();

        static int Evaluate(List<string> players, List<string> pool, List<int> characters,
                            Dictionary<string, List<Match>> trainSet, Dictionary<string, List<Match>> testSet,
                            Dictionary<string, Dictionary<int, InputProfile>> playerProfiles, Dictionary<string, InputProfile> characterProfiles,
                            Dictionary<string, InputProfile[]> groupsOf, ProfileOptions opt, int train, int test, int seed, int frameDelay,
                            long recordedFrames, string output, Stopwatch sw, int gruHidden, int gruEpochs)
        {
            string CharName(int c) => Characters.Get(c).Name;
            string Unit(string p, int c) => p + "@" + CharName(c);
            var units = characters.SelectMany(c => players.Select(p => Unit(p, c))).ToList();
            var charOf = new Dictionary<string, int>();
            foreach (int c in characters) foreach (var p in players.Concat(pool)) charOf[Unit(p, c)] = c;
            string charList = string.Join(", ", characters.Select(CharName));


            if (gruHidden > 0)
            {
                IEnumerable<int> Symbols(IEnumerable<string> who) => who.SelectMany(p => trainSet[p].Take(train)).SelectMany(m =>
                    Enumerable.Range(0, m.Frames).Select(f => Situation.Relative(InputProfile.Symbol(m.Inputs[m.Side][f]), m.Situations[f])))
                    .GroupBy(s => s).Where(g => g.Count() >= 5).OrderByDescending(g => g.Count()).Select(g => g.Key);
                foreach (int ch in characters)
                {
                    var chPool = pool.Select(p => Unit(p, ch)).ToList();
                    var everyone = chPool.Concat(players.Select(p => Unit(p, ch))).ToList();
                    for (int i = 0; i < everyone.Count; i++) gruPlayerIndex[everyone[i]] = i;
                    var pop = new GruModel(Symbols(chPool), gruHidden, 0, 0, seed) { Label = $"{CharName(ch)}: GRU, NEW PLAYER (character pool only)" };
                    var all = new GruModel(Symbols(everyone), gruHidden, everyone.Count, 8, seed) { Label = $"{CharName(ch)}: GRU (pool + test players' training matches)" };
                    var popData = chPool.SelectMany(p => trainSet[p].Take(train)).Select(m => pop.Encode(m.Inputs[m.Side], m.Situations, m.Frames, -1)).ToList();
                    var allData = everyone.SelectMany(p => trainSet[p].Take(train).Select(m => all.Encode(m.Inputs[m.Side], m.Situations, m.Frames, gruPlayerIndex[p]))).ToList();
                    Console.Error.WriteLine($"training {pop.Label}: {popData.Count} matches, {pop.ParameterCount:N0} parameters...");
                    pop.Train(popData, gruEpochs, seed: seed, log: Console.Error.WriteLine);
                    Console.Error.WriteLine($"training {all.Label}: {allData.Count} matches, {all.ParameterCount:N0} parameters...");
                    all.Train(allData, gruEpochs, seed: seed, log: Console.Error.WriteLine);
                    gruPop[ch] = pop;
                    gruAll[ch] = all;
                }
            }
            else EvalPredictors = EvalPredictors.Where(p => p != GruKnown && p != GruNew && p != HybridKnown && p != HybridNew).ToArray();
            bool hasGru = gruAll.Count > 0;
            if (profilesOnly)
                EvalPredictors = new[] { "STANDARD", "MARKOV+RUN", "CHARACTER", "PLAYER", "PLAYER+CHARACTER", NewPlayer };

            var presets = NetworkCondition.RelayPresets(frameDelay);
            var conditions = presets.Select(n => new EvalCondition { Name = n.Name, Net = n }).ToList();
            for (int lag = 1; lag <= RollbackEmulator.MaxPredictionFrames; lag++) conditions.Add(new EvalCondition { Name = "LAG" + lag, Lag = lag });
            var main = conditions.First(c => c.Name == "POOR");

            IInputPredictor Create(string pred, string player)
            {
                var o = opt;
                int ch = charOf[player];
                var groups = o.GroupWarmup == int.MaxValue ? null : groupsOf[player];
                var streams = trainSet[player].Take(train).Select(m => m.Inputs[m.Side]).ToList();
                switch (pred)
                {
                    case "STANDARD": return new StandardPredictor();
                    case "MARKOV1": return new MarkovPredictor(MarkovContext.Order1, streams, o.Adapt, o.MatchWeight);
                    case "MARKOV2": return new MarkovPredictor(MarkovContext.Order2, streams, o.Adapt, o.MatchWeight);
                    case "MARKOV+RUN": return new MarkovPredictor(MarkovContext.Run, streams, o.Adapt, o.MatchWeight);
                    case "CHARACTER": return InputPredictors.Create(PredictorType.Character, null, characterProfiles[player], o, groups);
                    case "PLAYER": return InputPredictors.Create(PredictorType.Player, playerProfiles[player][train], null, o, groups);
                    case "PLAYER+CHARACTER": return InputPredictors.Create(PredictorType.PlayerCharacter, playerProfiles[player][train], characterProfiles[player], o, groups);
                    case NewPlayer: return InputPredictors.Create(PredictorType.PlayerCharacter, null, characterProfiles[player], o, groups);
                    case GruKnown: return new GruPredictor(gruAll[ch], gruPlayerIndex[player], GruKnown);
                    case GruNew: return new GruPredictor(gruPop[ch], -1, GruNew);
                    case HybridKnown: return new HybridPredictor(new GruPredictor(gruAll[ch], gruPlayerIndex[player], GruKnown), HybridKnown);
                    case HybridNew: return new HybridPredictor(new GruPredictor(gruPop[ch], -1, GruNew), HybridNew);
                    case Knn:
                        var index = knnIndex.GetOrAdd(player, p => new Lazy<KnnIndex>(() =>
                            new KnnIndex(trainSet[p].Take(train).Select(m => (m.Inputs[m.Side], m.Situations, m.Frames))))).Value;
                        return new KnnPredictor(Knn, index);
                    case HedgeKnown:
                        {
                            var experts = new List<IInputPredictor> { new StandardPredictor(), Create("MARKOV+RUN", player), Create("PLAYER+CHARACTER", player) };
                            if (hasGru) experts.Add(Create(GruKnown, player));
                            return new HedgePredictor(HedgeKnown, experts.ToArray());
                        }
                    case HedgeNew:
                        {
                            var experts = new List<IInputPredictor> { new StandardPredictor(), new MarkovPredictor(MarkovContext.Run, null, true, o.MatchWeight), Create(NewPlayer, player) };
                            if (hasGru) experts.Add(Create(GruNew, player));
                            return new HedgePredictor(HedgeNew, experts.ToArray());
                        }
                    default: throw new ArgumentException(pred);
                }
            }

            var jobs = new List<(EvalCondition c, string pred, string unit)>();
            foreach (var c in conditions) foreach (var pred in EvalPredictors) foreach (var u in units) jobs.Add((c, pred, u));
            var results = new RollbackStats[jobs.Count][];
            var ticks = new long[jobs.Count];
            var calls = new long[jobs.Count];
            Console.Error.WriteLine($"evaluation: emulating {jobs.Count * test:N0} match replays...");
            int done = 0;
            Parallel.For(0, jobs.Count, k =>
            {
                var (c, pred, unit) = jobs[k];
                var byOpponent = characters.Select(_ => new RollbackStats()).ToArray();
                foreach (var m in testSet[unit])
                {
                    var timed = new TimedPredictor(Create(pred, unit));
                    byOpponent[characters.IndexOf(m.OpponentCharacter)].Add(RollbackEmulator.Run(m.Settings, m.Inputs, m.Frames, m.Side, timed, c.Arrivals(m)));
                    ticks[k] += timed.Ticks; calls[k] += timed.Calls;
                }
                results[k] = byOpponent;
                int d = System.Threading.Interlocked.Increment(ref done);
                if (d % 2000 == 0) Console.Error.WriteLine($"  {d:N0} of {jobs.Count:N0} ({sw.Elapsed.TotalSeconds:0} s)");
            });
            var stats = new Dictionary<(string c, string pred, string unit), RollbackStats[]>();
            var cost = new Dictionary<string, (long ticks, long calls)>();
            for (int k = 0; k < jobs.Count; k++)
            {
                stats[(jobs[k].c.Name, jobs[k].pred, jobs[k].unit)] = results[k];
                if (jobs[k].c == main)
                {
                    cost.TryGetValue(jobs[k].pred, out var t);
                    cost[jobs[k].pred] = (t.ticks + ticks[k], t.calls + calls[k]);
                }
            }

            Console.Error.WriteLine("evaluation: timing each predictor on one thread...");
            var timing = new Dictionary<string, (long calls, double mean, double p99, double max)>();
            foreach (var pred in EvalPredictors)
            {
                var perCall = new List<long>();
                var warm = testSet[units[0]][0];   // untimed warm-up (JIT, caches)
                RollbackEmulator.Run(warm.Settings, warm.Inputs, warm.Frames, warm.Side, Create(pred, units[0]), main.Arrivals(warm));
                foreach (var u in units)
                {
                    var m = testSet[u][0];
                    if (pred == Knn && knnIndex.TryGetValue(u, out var ki)) ki.Value.memo.Clear();
                    var rec = new RecordingPredictor(Create(pred, u), perCall);
                    RollbackEmulator.Run(m.Settings, m.Inputs, m.Frames, m.Side, rec, main.Arrivals(m));
                }
                perCall.Sort();
                double Us(long t) => t * 1e6 / Stopwatch.Frequency;
                timing[pred] = perCall.Count == 0 ? (0, 0, 0, 0)
                    : (perCall.Count, Us(perCall.Sum()) / perCall.Count, Us(perCall[(int)(0.99 * (perCall.Count - 1))]), Us(perCall[^1]));
                Console.Error.WriteLine($"  {pred}: {timing[pred].mean:0.00} µs per guess ({sw.Elapsed.TotalSeconds:0} s)");
            }
            sw.Stop();

            var sb = new StringBuilder();
            string F(double x, string fmt = "0.0") => double.IsNaN(x) ? "-" : x.ToString(fmt, CultureInfo.InvariantCulture);
            string S(double x) => double.IsFinite(x) ? Math.Round(x).ToString("+0;-0;0", CultureInfo.InvariantCulture) : "-";
            string P(double p) => double.IsNaN(p) ? "-" : p < 0.001 ? "<0.001" : p.ToString("0.000", CultureInfo.InvariantCulture);
            double Ratio(double a, double b) => b > 0 ? a / b : double.NaN;
            string Chg(double now, double baseline) => baseline <= 0 ? "-" : S((now / baseline - 1) * 100) + "%";

            var whole = new Dictionary<(string c, string pred, string p), RollbackStats>();
            RollbackStats Of(string c, string pred, string p, Func<int, int, bool> only = null)
            {
                if (only == null && whole.TryGetValue((c, pred, p), out var cached)) return cached;
                var t = new RollbackStats();
                foreach (int ch in characters)
                {
                    var by = stats[(c, pred, Unit(p, ch))];
                    for (int o = 0; o < characters.Count; o++)
                        if (only == null || only(ch, characters[o])) t.Add(by[o]);
                }
                if (only == null) whole[(c, pred, p)] = t;
                return t;
            }
            RollbackStats Total(string c, string pred, IEnumerable<string> ps, Func<int, int, bool> only = null)
            {
                var t = new RollbackStats();
                foreach (var p in ps) t.Add(Of(c, pred, p, only));
                return t;
            }
            double Rate(IReadOnlyList<string> ps, string c, string pred, Func<RollbackStats, double> metric) => metric(Total(c, pred, ps));


            Func<RollbackStats, double> Shown = s => s.WrongFramesShownPerMinute;

            int desyncs = results.Sum(r => r.Sum(x => x.Desyncs)), replays = results.Sum(r => r.Sum(x => x.Matches));
            sb.AppendLine("# Rollback prediction: evaluation");
            sb.AppendLine();
            sb.AppendLine($"Game version **{FightGame.DFIRVersion}** (simulation {SimFingerprint.Value}). Characters: {charList}. Situation scheme {Situation.Scheme}" +
                          (Situation.HasOpponent(Situation.Scheme) ? " (GRU and KNN see only the own-fighter part: no opponent context)" : "") + ". Generated by " +
                          $"`dotnet run -c Release --project Tools/RollbackLab -- --eval` (seed {seed}, {sw.Elapsed.TotalSeconds:0} s). " +
                          "Seeded, so it is reproducible. The exploratory report with the ablations is [ROLLBACK_EXPERIMENTS.md](ROLLBACK_EXPERIMENTS.md).");
            sb.AppendLine();
            sb.AppendLine("## Method");
            sb.AppendLine();
            sb.AppendLine($"* **Players:** {players.Count} test players ({string.Join(", ", players.Where(p => !IsGen(p)))} and " +
                          $"{players.Count(IsGen)} generated players). {recordedFrames:N0} recorded frames in all. The character profiles come from a " +
                          $"separate pool of {pool.Count} generated players who are never tested.");
            sb.AppendLine($"* **Characters:** every player plays each of {charList}. On each character they have {train} training matches " +
                          $"(profiles, Markov tables, kNN, GRU) and {test} held-out test matches; the opposing character takes turns, so " +
                          $"{(characters.Count > 1 ? "one match in " + characters.Count + " is a mirror match" : "every match is a mirror match")}. " +
                          "Profiles and models are per player *and* character, as in the game (a player's ZEN profile is not used when they play GARNET). " +
                          "They do not know the opposing character.");
            sb.AppendLine("* **Predictors** (the guess for the remote player's inputs that have not arrived):");
            sb.AppendLine("  * STANDARD: GGPO's rule, repeat the last received input.");
            sb.AppendLine("  * MARKOV1 / MARKOV2 / MARKOV+RUN: plain Markov chains of the player's raw inputs (no game situation, no facing): next input given the current one, the last two frames', or the current one and how long it has been held. Same training matches and in-match learning as the profiles.");
            sb.AppendLine("  * CHARACTER: the population profile alone (how everyone in the pool plays the character).");
            sb.AppendLine("  * PLAYER / PLAYER+CHARACTER: the player's own profile (alone / backed by the character profile), with the default `ProfileOptions`.");
            sb.AppendLine("  * NEW PLAYER: PLAYER+CHARACTER for a player with no earlier matches (character profile plus in-match learning).");
            sb.AppendLine("  * KNN: k-nearest neighbours (after Asayama et al. 2015): the next input most common among the 20 most similar moments of " +
                          "the player's training matches, with the same current input; similarity counts differences in action class, readiness, " +
                          "distance, opponent attacking, previous input and how long the input is held. No in-match learning.");
            sb.AppendLine("  * GRU + FALLBACK (hybrid, after Lioret et al. 2022): the GRU, but it switches to GGPO's rule while that has guessed " +
                          "better over the last 600 received frames (scored on the guesses GGPO actually checked).");
            sb.AppendLine("  * HEDGE (mixture): prediction with expert advice. Each frame it takes the weighted vote of STANDARD, MARKOV+RUN, " +
                          "PLAYER+CHARACTER and GRU; every received frame each expert whose guess was wrong has its weight multiplied by " +
                          "e^-0.3, then 0.2% of the weight is shared out evenly (fixed share), so the mixture follows whichever predictor is " +
                          "currently best. HEDGE, NEW PLAYER mixes STANDARD, MARKOV+RUN learning in the match only, NEW PLAYER and GRU, NEW PLAYER.");
            if (hasGru)
            {
                sb.AppendLine($"  * GRU / GRU, NEW PLAYER: a neural sequence model (gated recurrent unit, {gruAll[characters[0]].H} hidden units), one per character, trained offline on the " +
                              "next-input prediction task with the same information as the profiles: the previous input (facing-relative), how long it has " +
                              "been held, the situation before the frame. GRU is trained on the character pool and every test player's training matches, " +
                              "with a learned embedding of who is playing (the counterpart of PLAYER+CHARACTER); GRU, NEW PLAYER only on the character pool " +
                              "(the counterpart of NEW PLAYER). Its recurrent state is its in-match memory; it does not update its weights during a match, and it " +
                              "has no fallback to STANDARD.");
                sb.AppendLine();
                sb.AppendLine("    | Model | Parameters | Training frames | Epochs | Training loss | Training next-frame accuracy | Training time |");
                sb.AppendLine("    |---|---|---|---|---|---|---|");
                foreach (int ch in characters)
                    foreach (var g in new[] { gruAll[ch], gruPop[ch] })
                        sb.AppendLine($"    | {g.Label} | {g.ParameterCount:N0} | {g.TrainFrames:N0} | {g.Epochs} | {F(g.FinalLoss, "0.000")} | {F(g.FinalAccuracy * 100, "0.0")}% | {F(g.TrainSeconds, "0")} s |");
                sb.AppendLine();
                sb.AppendLine("    Training uses Adam (learning rate 0.002), cross-entropy, truncated backpropagation through time over 128-frame chunks with " +
                              "the hidden state carried through each match, 32 matches per update, gradient norm clipped at 1. Plain C# (Tools/RollbackLab/Gru.cs). " +
                              "The GRU, kNN and HEDGE settings were chosen once and not tuned.");
            }
            sb.AppendLine($"* **Network:** the relay server's presets through GGPO's packet model (`RollbackEmulator.NetworkArrivals`): one packet per frame " +
                          $"carrying every unacknowledged input, each with its own latency (half the ping plus 0..jitter ms) and loss; frame delay {frameDelay}.");
            foreach (var n in presets) sb.AppendLine($"  * {n}");
            sb.AppendLine("  * Lag sweep: a constant 1..8 frames ahead of the received inputs, no jitter or loss. GGPO never runs 8 frames ahead (it stalls at 8), so lag 8 gives the same numbers as lag 7.");
            sb.AppendLine("* **What the player sees.** A rollback is *visible* if a fighter's position, action or move changed when it was corrected. " +
                          "**Frames shown wrong** adds up how many frames each visible rollback rewrote: how long the screen showed something that " +
                          "did not happen. It is the headline metric, because the number of rollbacks counts corrections nobody can see and ignores " +
                          "how long each wrong picture stayed up. The *jump* is the largest distance a fighter moved at the correction (pixels, the game " +
                          "is 960 px wide); a *ghost hit* is a correction that changed a fighter's health.");
            sb.AppendLine("* **Types of wrong guess.** Each rollback is classified at its first wrong frame, against the input of the frame before: " +
                          "*missed change* (the guess held the input, the player changed it: their action shows up late), *phantom change* (the guess " +
                          "changed the input, the player held it: the screen showed something the player never did), *wrong change* (both changed, to " +
                          "different inputs). STANDARD can only miss changes.");
            sb.AppendLine("* **Unit of analysis: the player.** Rates are per minute of play, pooled over a player's test matches on every character. 95% confidence " +
                          "intervals: percentile bootstrap over players (2000 resamples). Tests: two-sided Wilcoxon signed-rank on the per-player " +
                          "difference in frames shown wrong (same matches, same packet timings), Holm-corrected within each table.");
            sb.AppendLine();
            sb.AppendLine("## Validity");
            sb.AppendLine();
            sb.AppendLine($"* Every emulated replay ended in the same state as a straight replay: **{desyncs} desyncs in {replays:N0} replays**.");
            sb.AppendLine("* The emulator gives exactly the rollback counts of two real GGPO peers on the same inputs at a constant delay " +
                          "(`GgpoPredictionTests`). The packet model (jitter, loss) is a model of the relay server; it has not been checked against real sessions.");
            sb.AppendLine();

            string[] preds = EvalPredictors;
            var pRaw = new List<double>();
            var testRows = new List<(string pred, double p, int better)>();
            foreach (var pred in preds.Where(x => x != "STANDARD"))
            {
                var diffs = players.Select(p => Shown(Of(main.Name, pred, p)) - Shown(Of(main.Name, "STANDARD", p))).ToList();
                var (z, pv, r, n) = Stats.Wilcoxon(diffs);
                testRows.Add((pred, pv, diffs.Count(d => d < 0)));
                pRaw.Add(pv);
            }
            var pHolm = Stats.Holm(pRaw);
            var std = Total(main.Name, "STANDARD", players);

            sb.AppendLine($"## Main result: {main.Net}");
            sb.AppendLine();
            sb.AppendLine("| Predictor | Frames shown wrong/min [95% CI] | Change vs STANDARD [95% CI] | Players helped | Worst player | p (Holm) | Visible rollbacks/min | Ghost hits/min | Jumps ≥ 16 px/min | All rollbacks/min | µs per guess |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
            foreach (var pred in preds)
            {
                var t = Total(main.Name, pred, players);
                var ci = Stats.Bootstrap(players, ps => Rate(ps, main.Name, pred, Shown), seed: seed);
                string change = "-", helped = "-", pp = "-", worst = "-";
                if (pred != "STANDARD")
                    worst = Chg(players.Max(p => Ratio(Shown(Of(main.Name, pred, p)), Shown(Of(main.Name, "STANDARD", p)))), 1);
                bool isStd = pred == "STANDARD";
                if (!isStd)
                {
                    var cci = Stats.Bootstrap(players, ps => Ratio(Rate(ps, main.Name, pred, Shown), Rate(ps, main.Name, "STANDARD", Shown)) - 1, seed: seed);
                    change = $"{Chg(Shown(t), Shown(std))} [{S(cci.lo * 100)}, {S(cci.hi * 100)}]";
                    int i = testRows.FindIndex(x => x.pred == pred);
                    helped = $"{testRows[i].better} of {players.Count}";
                    pp = P(pHolm[i]);
                }
                string With(double v, double b, string fmt = "0.0") => isStd ? F(v, fmt) : $"{F(v, fmt)} ({Chg(v, b)})";
                double big = t.ShareOfPopsAtLeast(16) * t.RollbacksPerMinute, bigStd = std.ShareOfPopsAtLeast(16) * std.RollbacksPerMinute;
                sb.AppendLine($"| {pred} | {F(Shown(t))} [{F(ci.lo)}, {F(ci.hi)}] | {change} | {helped} | {worst} | {pp} | " +
                              $"{With(t.VisibleRollbacksPerMinute, std.VisibleRollbacksPerMinute)} | {With(t.GhostHitsPerMinute, std.GhostHitsPerMinute, "0.00")} | " +
                              $"{With(big, bigStd)} | {With(t.RollbacksPerMinute, std.RollbacksPerMinute)} | {F(timing[pred].mean, "0.0")} |");
            }
            sb.AppendLine();
            sb.AppendLine("Negative change = less shown wrong. \"Players helped\": players with fewer frames shown wrong than under STANDARD. " +
                          "\"Worst player\": the change for the player it served worst (positive = that player saw more wrong frames than under STANDARD). " +
                          "µs per guess: mean time of one guess, measured on one thread with nothing else running (see [Cost](#cost)). " +
                          "The last column counts every rollback, visible or not; it falls further than what the player sees, because the wrong " +
                          "guesses that are easiest to avoid are also the ones that change least on screen.");
            sb.AppendLine();

            var pairs = new (string a, string b)[]
                {
                ("PLAYER", "PLAYER+CHARACTER"), ("KNN", "PLAYER+CHARACTER"), (GruKnown, "PLAYER+CHARACTER"), (HybridKnown, "PLAYER+CHARACTER"),
                (HedgeKnown, "PLAYER+CHARACTER"), (GruNew, NewPlayer), (HybridNew, NewPlayer), (HedgeNew, NewPlayer), (NewPlayer, "PLAYER+CHARACTER"),
                }.Where(x => preds.Contains(x.a) && preds.Contains(x.b)).ToList();
            var pairTests = pairs.Select(x =>
            {
                var diffs = players.Select(p => Shown(Of(main.Name, x.a, p)) - Shown(Of(main.Name, x.b, p))).ToList();
                var (z, pv, r, n) = Stats.Wilcoxon(diffs);
                return (pv, lower: diffs.Count(d => d < 0), higher: diffs.Count(d => d > 0));
            }).ToList();
            var pairHolm = Stats.Holm(pairTests.Select(x => x.pv).ToList());
            sb.AppendLine($"## Head to head ({main.Name})");
            sb.AppendLine();
            sb.AppendLine("Frames shown wrong per minute of predictor A against predictor B, paired over players.");
            sb.AppendLine();
            sb.AppendLine("| A | B | A | B | A vs B [95% CI] | Players with A lower | A higher | p (Holm) |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|");
            for (int i = 0; i < pairs.Count; i++)
            {
                var (a, b) = pairs[i];
                double va = Shown(Total(main.Name, a, players)), vb = Shown(Total(main.Name, b, players));
                var ci = Stats.Bootstrap(players, ps => Ratio(Rate(ps, main.Name, a, Shown), Rate(ps, main.Name, b, Shown)) - 1, seed: seed);
                sb.AppendLine($"| {a} | {b} | {F(va)} | {F(vb)} | {Chg(va, vb)} [{S(ci.lo * 100)}, {S(ci.hi * 100)}] | " +
                              $"{pairTests[i].lower} of {players.Count} | {pairTests[i].higher} | {P(pairHolm[i])} |");
            }
            sb.AppendLine();

            // Types of wrong guess.
            sb.AppendLine($"## Types of wrong guess ({main.Name})");
            sb.AppendLine();
            sb.AppendLine("Rollbacks per minute by the Type of wrong guess that started them, the share of each Type that was visible, and the " +
                          "frames shown wrong per minute each Type caused.");
            sb.AppendLine();
            sb.AppendLine("| Predictor | Missed/min | Phantom/min | Wrong change/min | Visible: missed | phantom | wrong change | Frames shown wrong/min: missed | phantom | wrong change | Ghost hits/min: missed | phantom + wrong change |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
            foreach (var pred in preds)
            {
                var t = Total(main.Name, pred, players);
                string Share(int k) => t.RollbacksByType[k] == 0 ? "-" : F(100.0 * t.VisibleByType[k] / t.RollbacksByType[k], "0") + "%";
                const int M = RollbackStats.Missed, Ph = RollbackStats.Phantom, W = RollbackStats.WrongChange;
                sb.AppendLine($"| {pred} | {F(t.PerMinute(t.RollbacksByType[M]))} | {F(t.PerMinute(t.RollbacksByType[Ph]))} | {F(t.PerMinute(t.RollbacksByType[W]))} | " +
                              $"{Share(M)} | {Share(Ph)} | {Share(W)} | " +
                              $"{F(t.PerMinute(t.WrongFramesByType[M]))} | {F(t.PerMinute(t.WrongFramesByType[Ph]))} | {F(t.PerMinute(t.WrongFramesByType[W]))} | " +
                              $"{F(t.PerMinute(t.GhostHitsByType[M]), "0.00")} | {F(t.PerMinute(t.GhostHitsByType[Ph] + t.GhostHitsByType[W]), "0.00")} |");
            }
            sb.AppendLine();


            sb.AppendLine($"## Distributions ({main.Name})");
            sb.AppendLine();
            sb.AppendLine("Rollback length (frames re-simulated) and the largest jump at each correction, as quantiles over all rollbacks. " +
                          "The mean jump is per rollback, so it rises when a predictor removes mostly the small corrections; " +
                          "the jumps per minute in the main table are the fair comparison.");
            sb.AppendLine();
            sb.AppendLine("| Predictor | Rollbacks | Length p50 | p90 | p99 | Jump p50 px | p90 | p99 | Mean jump px |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|");
            foreach (var pred in preds)
            {
                var t = Total(main.Name, pred, players);
                sb.AppendLine($"| {pred} | {t.Rollbacks:N0} | {t.RollbackLengthQuantile(0.5)} | {t.RollbackLengthQuantile(0.9)} | {t.RollbackLengthQuantile(0.99)} | " +
                              $"{t.PopQuantile(0.5)} | {t.PopQuantile(0.9)} | {t.PopQuantile(0.99)} | {F(t.MeanPop)} |");
            }
            sb.AppendLine();
            sb.AppendLine("Jump quantiles are the lower edge of the bucket (0, 1, 2, 4, 8, 16, 32, 64, 128+ px).");
            sb.AppendLine();

            sb.AppendLine($"## Network conditions (frame delay {frameDelay})");
            sb.AppendLine();
            sb.AppendLine("Frames shown wrong per minute (change vs STANDARD). Stall = ticks both peers spent paused at GGPO's prediction barrier (8 frames past the last received input), as a share of the match's frames.");
            sb.AppendLine();
            sb.AppendLine("| Predictor | " + string.Join(" | ", presets.Select(n => n.Name)) + " |");
            sb.AppendLine("|---|" + string.Concat(presets.Select(_ => "---|")));
            foreach (var pred in preds)
                sb.AppendLine($"| {pred} | " + string.Join(" | ", presets.Select(n =>
                {
                    double v = Shown(Total(n.Name, pred, players)), b = Shown(Total(n.Name, "STANDARD", players));
                    return pred == "STANDARD" ? F(v) : $"{F(v)} ({Chg(v, b)})";
                })) + " |");
            sb.AppendLine("| *stall* | " + string.Join(" | ", presets.Select(n => F(Total(n.Name, "STANDARD", players).StallShare * 100, "0.0") + "%")) + " |");
            sb.AppendLine();

            var lags = conditions.Where(c => c.Net == null).ToList();
            string lagHeader = "| Predictor | " + string.Join(" | ", lags.Select(c => c.Lag.ToString(CultureInfo.InvariantCulture))) + " |";
            string lagRule = "|---|" + string.Concat(lags.Select(_ => "---|"));
            sb.AppendLine("## Lag sweep");
            sb.AppendLine();
            sb.AppendLine("A constant lag (frames the peer runs ahead of the received inputs), no jitter or loss. At a constant lag every wrong " +
                          "guess is one rollback of exactly the lag, so the *number* of rollbacks does not depend on the lag " +
                          $"(STANDARD: {F(Total(lags[0].Name, "STANDARD", players).RollbacksPerMinute)}/min at every lag); what grows is how long the wrong picture stays up.");
            sb.AppendLine();
            sb.AppendLine("Frames shown wrong per minute:");
            sb.AppendLine();
            sb.AppendLine(lagHeader);
            sb.AppendLine(lagRule);
            foreach (var pred in preds)
                sb.AppendLine($"| {pred} | " + string.Join(" | ", lags.Select(c => F(Shown(Total(c.Name, pred, players))))) + " |");
            sb.AppendLine();
            sb.AppendLine("Change vs STANDARD:");
            sb.AppendLine();
            sb.AppendLine(lagHeader);
            sb.AppendLine(lagRule);
            foreach (var pred in preds.Where(x => x != "STANDARD"))
                sb.AppendLine($"| {pred} | " + string.Join(" | ", lags.Select(c =>
                    Chg(Shown(Total(c.Name, pred, players)), Shown(Total(c.Name, "STANDARD", players))))) + " |");
            sb.AppendLine();
            sb.AppendLine("Share of rollbacks that are visible:");
            sb.AppendLine();
            sb.AppendLine(lagHeader);
            sb.AppendLine(lagRule);
            foreach (var pred in new[] { "STANDARD", "PLAYER+CHARACTER", NewPlayer })
                sb.AppendLine($"| {pred} | " + string.Join(" | ", lags.Select(c =>
                {
                    var t = Total(c.Name, pred, players);
                    return t.Rollbacks == 0 ? "-" : F(100.0 * t.VisibleRollbacks / t.Rollbacks, "0") + "%";
                })) + " |");
            sb.AppendLine();


            if (characters.Count > 1)
            {
                sb.AppendLine($"## By character ({main.Name})");
                sb.AppendLine();
                sb.AppendLine("Frames shown wrong per minute (change vs STANDARD) by the character the predicted player plays, over all opposing characters.");
                sb.AppendLine();
                sb.AppendLine("| Predictor | " + string.Join(" | ", characters.Select(CharName)) + " |");
                sb.AppendLine("|---|" + string.Concat(characters.Select(_ => "---|")));
                foreach (var pred in preds)
                    sb.AppendLine($"| {pred} | " + string.Join(" | ", characters.Select(ch =>
                    {
                        double v = Shown(Total(main.Name, pred, players, (c, o) => c == ch)), b = Shown(Total(main.Name, "STANDARD", players, (c, o) => c == ch));
                        return pred == "STANDARD" ? F(v) : $"{F(v)} ({Chg(v, b)})";
                    })) + " |");
                sb.AppendLine();

                var mirrorRows = new (string name, Func<int, int, bool> only)[] { ("Mirror matches", (c, o) => c == o), ("Other matches", (c, o) => c != o) };
                var mirrorTests = new List<double>();
                var shortList = new[] { "MARKOV+RUN", "KNN", "PLAYER+CHARACTER", NewPlayer, GruKnown, HedgeKnown }.Where(preds.Contains).ToList();
                sb.AppendLine("**Mirror matches against the rest.** Frames shown wrong per minute (change vs STANDARD). The last column tests whether " +
                              "the change differs between the two, paired over players (Wilcoxon on the per-player difference of the two relative changes, Holm-corrected).");
                sb.AppendLine();
                sb.AppendLine("| Predictor | Mirror matches | Other matches | p (Holm) |");
                sb.AppendLine("|---|---|---|---|");
                double Rel(string pred, string p, Func<int, int, bool> only)
                {
                    double b = Shown(Of(main.Name, "STANDARD", p, only));
                    return b <= 0 ? 0 : Shown(Of(main.Name, pred, p, only)) / b - 1;
                }
                foreach (var pred in shortList)
                    mirrorTests.Add(Stats.Wilcoxon(players.Select(p => Rel(pred, p, mirrorRows[0].only) - Rel(pred, p, mirrorRows[1].only)).ToList()).p);
                var mirrorHolm = Stats.Holm(mirrorTests);
                {
                    var cells = mirrorRows.Select(r => F(Shown(Total(main.Name, "STANDARD", players, r.only))));
                    sb.AppendLine($"| STANDARD | {string.Join(" | ", cells)} | - |");
                }
                for (int i = 0; i < shortList.Count; i++)
                {
                    var cells = mirrorRows.Select(r =>
                    {
                        double v = Shown(Total(main.Name, shortList[i], players, r.only)), b = Shown(Total(main.Name, "STANDARD", players, r.only));
                        return $"{F(v)} ({Chg(v, b)})";
                    });
                    sb.AppendLine($"| {shortList[i]} | {string.Join(" | ", cells)} | {P(mirrorHolm[i])} |");
                }
                sb.AppendLine();

                foreach (var pred in new[] { "PLAYER+CHARACTER", NewPlayer })
                {
                    sb.AppendLine($"**Every pairing, {pred}.** Change in frames shown wrong vs STANDARD (STANDARD's frames shown wrong per minute); rows: the predicted player's character, columns: the opposing character.");
                    sb.AppendLine();
                    sb.AppendLine("| Plays | vs " + string.Join(" | vs ", characters.Select(CharName)) + " |");
                    sb.AppendLine("|---|" + string.Concat(characters.Select(_ => "---|")));
                    foreach (int ch in characters)
                        sb.AppendLine($"| {CharName(ch)} | " + string.Join(" | ", characters.Select(op =>
                        {
                            double v = Shown(Total(main.Name, pred, players, (c, o) => c == ch && o == op)), b = Shown(Total(main.Name, "STANDARD", players, (c, o) => c == ch && o == op));
                            return $"{Chg(v, b)} ({F(b)})";
                        })) + " |");
                    sb.AppendLine();
                }
            }

            sb.AppendLine($"## Per player ({main.Name})");
            sb.AppendLine();
            sb.AppendLine("Frames shown wrong per minute (change vs STANDARD), over the player's matches on every character.");
            sb.AppendLine();
            sb.AppendLine("| Player | STANDARD | MARKOV+RUN | PLAYER+CHARACTER | NEW PLAYER |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var p in players)
            {
                double s0 = Shown(Of(main.Name, "STANDARD", p));
                string Cell(string pred) { double v = Shown(Of(main.Name, pred, p)); return $"{F(v)} ({Chg(v, s0)})"; }
                sb.AppendLine($"| {p} | {F(s0)} | {Cell("MARKOV+RUN")} | {Cell("PLAYER+CHARACTER")} | {Cell(NewPlayer)} |");
            }
            sb.AppendLine();

            sb.Append(CharacterSection(players, p => characters.Select(c => Unit(p, c)), testSet, playerProfiles, characterProfiles, groupsOf, opt, train, main, seed));

            sb.AppendLine("## Cost");
            sb.AppendLine();
            sb.AppendLine($"Time per guess on this machine ({Environment.ProcessorCount} logical cores), measured on one thread after the main run with nothing else " +
                          $"running: the first test match of every player and character, {main.Name} network, after one untimed warm-up match. " +
                          "The tail matters more than the mean for a frame budget: a rollback asks for several guesses within one frame. " +
                          "The last column is the time during the parallel run (every core busy), for comparison. " +
                          "Single-guess maxima are not shown: they measure garbage-collection and scheduler pauses, not the predictors. " +
                          "Clean times varied by about 25% between two runs of this evaluation; the order of the predictors did not change.");
            sb.AppendLine();
            sb.AppendLine("| Predictor | Guesses timed | µs per guess (mean) | p99 | Parallel run: µs per guess |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var pred in preds)
            {
                var (t, c) = cost[pred];
                var tm = timing[pred];
                sb.AppendLine($"| {pred} | {tm.calls:N0} | {F(tm.mean, "0.00")} | {F(tm.p99, "0.0")} |{F(c == 0 ? 0 : t * 1e6 / Stopwatch.Frequency / c, "0.00")} |");
            }
            var sizes = units.Select(u => playerProfiles[u][train].ToBytes().Length).ToList();
            var charSizes = characters.Select(c => characterProfiles[Unit(players[0], c)].ToBytes().Length).ToList();
            sb.AppendLine();
            sb.AppendLine($"* Player profile (one character, {train} matches): {sizes.Average() / 1024:0} KB on average ({sizes.Min() / 1024}..{sizes.Max() / 1024} KB). " +
                          $"Character profile: {charSizes.Min() / 1024}..{charSizes.Max() / 1024} KB.");
            sb.AppendLine("* A wrong guess costs a rollback: re-simulating the frames since the wrong one. Re-simulated frames per second of play " +
                          $"({main.Name}): STANDARD {F(std.ResimFramesPerSecond)}, " +
                          $"PLAYER+CHARACTER {F(Total(main.Name, "PLAYER+CHARACTER", players).ResimFramesPerSecond)}.");
            sb.AppendLine();
            sb.AppendLine("## Limitations");
            sb.AppendLine();
            sb.AppendLine($"* The players are AI test players, not people. {characters.Count} of the game's {Characters.Count} characters ({charList}).");
            sb.AppendLine("* The baselines follow the idea of each cited method; they are not reproductions, and their settings were not tuned.");
            sb.AppendLine("* \"Visible\" compares the fighters' position, action and move at the moment of the correction; it does not see effects, sounds or the HUD.");
            sb.AppendLine("* Both peers stall at GGPO's prediction barrier, as in sync.cpp; GGPO's time synchronisation (the peer that is ahead waiting a few frames) is not modelled.");
            sb.AppendLine("* Network conditions are symmetric and independent per packet (as in the relay server); real links have bursts.");

            string report = sb.ToString();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            File.WriteAllText(output, report);
            Console.WriteLine(report);
            Console.Error.WriteLine($"{replays:N0} replays in {sw.Elapsed.TotalSeconds:0.0} s -> {output}" + (desyncs > 0 ? $"  ** {desyncs} DESYNCS **" : ""));
            return desyncs > 0 ? 1 : 0;
        }
    }
}

