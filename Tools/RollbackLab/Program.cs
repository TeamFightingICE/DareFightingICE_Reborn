// RollbackLab: offline experiments on rollback input prediction

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DFIR.Core.AI;
using DFIR.Core.AI.Rl;
using DFIR.Core.Prediction;
using DFIR.Core.Sim;

namespace DFIR.RollbackLab
{
    sealed class Match
    {
        public string Player, Opponent;
        public int Character, OpponentCharacter;
        public int Side;
        public int Seed;
        public MatchSettings Settings;
        public ushort[][] Inputs;
        public ushort[] Situations;
        public uint[] Extra;
        public int Frames;
    }

    sealed class OraclePredictor : IInputPredictor
    {
        readonly ushort[] truth;
        public OraclePredictor(ushort[] truth) { this.truth = truth; }
        public string Name => "ORACLE";
        public void BeginMatch() { }
        public ushort Predict(IRemoteHistory h, int frame) => truth[frame];
    }

    static partial class Program
    {
        static readonly string[] DefaultPlayers = { "RUSHDOWN", "ZONER", "TURTLE", "SHIMMY", "MASHER", "METRONOME", "NOISE", "RANDOM", "CPU", "FUNDAMENTALS" };
        static readonly HashSet<string> Controls = new HashSet<string> { "METRONOME", "NOISE" };

        static bool profilesOnly;

        static int Main(string[] args)
        {
            var players = DefaultPlayers.ToList();
            var predictors = new List<PredictorType> { PredictorType.Standard, PredictorType.Player, PredictorType.PlayerCharacter, PredictorType.Character };
            int population = 20, characterPool = 10, poolStart = 1001, populationStart = 1;
            int train = 20, test = -1, focusLag = 3, seed = 1;
            var jitters = new List<int> { 0, 2 };
            var lags = new List<int> { 1, 2, 3, 4, 6 };
            var curve = new List<int> { 1, 2, 5, 10, 20 };
            var opt = new ProfileOptions();
            int groupCount = 5;
            string output = null, saveProfiles = null, policy = "Assets/Resources/AI/rl_policy.bytes";
            bool eval = false;
            string explore = null, exploreArg = null;
            List<int> characters = null;
            int frameDelay = 2, gruHidden = 64, gruEpochs = 4;
            bool gru = true;
            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("missing value after " + args[i]);
                    int Int() => int.Parse(Next(), CultureInfo.InvariantCulture);
                    List<int> Ints() => Next().Split(',').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToList();
                    switch (args[i])
                    {
                        case "--players": players = Next().Split(',').Select(x => x.Trim().ToUpperInvariant()).ToList(); break;
                        case "--predictors":
                            predictors = new List<PredictorType>();
                            foreach (var p in Next().Split(','))
                            {
                                if (!InputPredictors.TryParse(p, out var k)) throw new ArgumentException("unknown predictor " + p);
                                predictors.Add(k);
                            }
                            break;
                        case "--population": population = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--character-pool": characterPool = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--population-start": populationStart = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--pool-start": poolStart = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--train": train = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--test": test = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--lags": lags = Ints(); break;
                        case "--focus-lag": focusLag = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--jitters": jitters = Ints(); break;
                        case "--curve": curve = Ints(); break;
                        case "--seed": seed = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--out": output = Next(); break;
                        case "--save-profiles": saveProfiles = Next(); break;
                        case "--policy": policy = Next(); break;
                        case "--blend": opt.Blend = (ProfileBlend)Enum.Parse(typeof(ProfileBlend), Next(), true); break;
                        case "--char-confidence": opt.CharacterConfidence = Int(); break;
                        case "--blend-k": opt.BlendK = Int(); break;
                        case "--adapt": opt.Adapt = Int() != 0; break;
                        case "--match-weight": opt.MatchWeight = Int(); break;
                        case "--guard": opt.Guard = Int() != 0; break;
                        case "--guard-window": opt.GuardWindow = Int(); break;
                        case "--guard-margin": opt.GuardMargin = Int(); break;
                        case "--visible-cost": opt.VisibleCost = Int(); break;
                        case "--change-margin": opt.ChangeMargin = Int(); break;
                        case "--groups": groupCount = Int(); break;
                        case "--group-warmup": opt.GroupWarmup = Int(); break;
                        case "--situation": Situation.Scheme = Int(); break;
                        case "--interpolate": opt.Interpolate = Int() != 0; break;
                        case "--factored": opt.Factored = Int() != 0; break;
                        case "--backoff-weight": opt.BackoffWeight = Int(); break;
                        case "--eval": eval = true; break;
                        case "--explore": eval = true; gru = false; explore = Next(); break;
                        case "--explore-arg": exploreArg = Next(); break;
                        case "--characters":
                            characters = Next().Split(',').Select(n => CharacterId(n.Trim())).ToList();
                            if (characters.Count == 0 || characters.Contains(-1)) throw new ArgumentException("unknown character in --characters");
                            break;
                        case "--frame-delay": frameDelay = Int(); break;
                        case "--gru-hidden": gruHidden = Int(); break;
                        case "--gru-epochs": gruEpochs = Int(); break;
                        case "--no-gru": gru = false; break;
                        case "--profiles-only": gru = false; profilesOnly = true; break;
                        case "--gru-gradcheck": Console.WriteLine($"GRU gradient check: worst relative error {GruModel.GradientCheck():0.0000}"); return 0;
                        default: Console.Error.WriteLine("unknown option " + args[i]); return 2;
                    }
                }
            }
            catch (Exception e) { Console.Error.WriteLine(e.Message); return 2; }
            output ??= explore != null ? "explore.md" : eval ? "docs/ROLLBACK_EVALUATION.md" : "docs/ROLLBACK_EXPERIMENTS.md";
            characters ??= eval ? new List<int> { Characters.Zen, Characters.Garnet, Characters.Lud, Characters.Nez } : new List<int> { Characters.Zen };
            characters = characters.Distinct().ToList();
            if (!eval) characters = characters.Take(1).ToList();
            if (test < 0) test = eval ? 2 * characters.Count : 6;
            bool keyed = eval;
            string CharName(int c) => Characters.Get(c).Name;
            string Unit(string p, int c) => keyed ? p + "@" + CharName(c) : p;

            for (int g = populationStart; g < populationStart + population; g++) if (!players.Contains("GEN" + g)) players.Add("GEN" + g);
            var pool = Enumerable.Range(Math.Max(1, poolStart), Math.Max(0, characterPool)).Select(g => "GEN" + g).ToList();
            if (pool.Any(players.Contains)) { Console.Error.WriteLine("character pool overlaps the test players"); return 2; }
            if (players.Contains("RL") && File.Exists(policy) && !RlPolicy.TryLoadDefault(File.ReadAllBytes(policy), out string err))
                Console.Error.WriteLine("RL policy not loaded: " + err);
            foreach (var p in players)
                if (CreateAi(p) == null) { Console.Error.WriteLine("unknown player " + p); return 2; }
            var basePlayers = players;
            var basePool = pool;
            players = characters.SelectMany(c => basePlayers.Select(p => Unit(p, c))).ToList();
            pool = characters.SelectMany(c => basePool.Select(p => Unit(p, c))).ToList();
            if (!predictors.Contains(PredictorType.Standard)) predictors.Insert(0, PredictorType.Standard);
            if (!lags.Contains(focusLag)) lags.Add(focusLag);
            lags.Sort();
            curve = curve.Where(c => c >= 1 && c <= train).Distinct().OrderBy(c => c).ToList();
            if (jitters.Count == 0) jitters.Add(0);
            int jitter = jitters[0];
            if (jitters.Any(j => j < 0)) { Console.Error.WriteLine("--jitters must be 0 or more"); return 2; }
            if (Situation.Scheme < 1 || Situation.Scheme > 4) { Console.Error.WriteLine("--situation must be 1..4"); return 2; }
            if (frameDelay < 0 || frameDelay > RollbackEmulator.MaxPredictionFrames)
            { Console.Error.WriteLine($"--frame-delay must be 0..{RollbackEmulator.MaxPredictionFrames}"); return 2; }
            if (lags.Any(l => l < 0 || l + jitters.Max() > RollbackEmulator.MaxPredictionFrames))
            { Console.Error.WriteLine($"lag + jitter must be 0..{RollbackEmulator.MaxPredictionFrames} (GGPO's prediction limit)"); return 2; }
            if (train < 1 || test < 1) { Console.Error.WriteLine("--train and --test must be at least 1"); return 2; }
            if (predictors.All(k => k == PredictorType.Standard)) { Console.Error.WriteLine("--predictors needs a profile predictor to compare with STANDARD"); return 2; }

            var sw = Stopwatch.StartNew();

            Console.Error.WriteLine($"recording {players.Count * (train + test) + pool.Count * train} matches...");
            var trainSet = new Dictionary<string, List<Match>>();
            var testSet = new Dictionary<string, List<Match>>();
            var jobs = new List<(string unit, string player, int ch, int pi, int j, bool isTest)>();
            foreach (int ch in characters)
            {
                for (int pi = 0; pi < basePlayers.Count; pi++)
                {
                    string u = Unit(basePlayers[pi], ch);
                    trainSet[u] = new List<Match>();
                    testSet[u] = new List<Match>();
                    for (int j = 0; j < train; j++) jobs.Add((u, basePlayers[pi], ch, pi, j, false));
                    for (int j = 0; j < test; j++) jobs.Add((u, basePlayers[pi], ch, pi, j, true));
                }
                for (int q = 0; q < basePool.Count; q++)
                {
                    string u = Unit(basePool[q], ch);
                    trainSet[u] = new List<Match>();
                    for (int j = 0; j < train; j++) jobs.Add((u, basePool[q], ch, basePlayers.Count + q, j, false));
                }
            }
            var recorded = new Match[jobs.Count];
            Parallel.For(0, jobs.Count, k =>
            {
                var (unit, player, ch, pi, j, isTest) = jobs[k];
                string opp = basePlayers[(pi + 1 + j) % basePlayers.Count];
                int oppCh = characters[j % characters.Count];
                int matchSeed = unchecked(seed * 1_000_003 + pi * 10_007 + (isTest ? 5_000 : 0) + j + ch * 7_000_003);
                int side = characters.Count % 2 == 0 ? (j + j / characters.Count) % 2 : j % 2;
                recorded[k] = Record(player, opp, side, matchSeed, ch, oppCh);
                recorded[k].Player = unit;
            });
            for (int k = 0; k < jobs.Count; k++)
                (jobs[k].isTest ? testSet : trainSet)[jobs[k].unit].Add(recorded[k]);
            long recordedFrames = recorded.Sum(m => (long)m.Frames);
            Console.Error.WriteLine($"  {recordedFrames:N0} frames in {sw.Elapsed.TotalSeconds:0.0} s");
            Profile(trainSet, players.Concat(pool).ToList(), train, out var playerProfiles, eval ? new[] { Lab.DevTrain, train } : null);
            var characterProfiles = new Dictionary<string, InputProfile>();
            var groups = new List<List<string>>();
            InputProfile[] groupProfiles = null;
            var groupsOf = new Dictionary<string, InputProfile[]>();
            foreach (int ch in characters)
            {
                var chPlayers = basePlayers.Select(p => Unit(p, ch)).ToList();
                var chPool = basePool.Select(p => Unit(p, ch)).ToList();
                if (chPool.Count > 0)
                {
                    var shared = new InputProfile { Label = $"{CharName(ch)}, character pool of {chPool.Count}" };
                    foreach (var o in chPool) shared.Merge(playerProfiles[o][train]);
                    foreach (var p in chPlayers) characterProfiles[p] = shared;
                }
                else
                    foreach (var p in chPlayers)
                    {
                        var c = new InputProfile { Label = $"{CharName(ch)} without {p}" };
                        foreach (var o in chPlayers) if (o != p) c.Merge(playerProfiles[o][train]);
                        characterProfiles[p] = c;
                    }
                if (saveProfiles != null)
                {
                    Directory.CreateDirectory(saveProfiles);
                    foreach (var p in chPlayers) File.WriteAllBytes(Path.Combine(saveProfiles, p + ".profile"), playerProfiles[p][train].ToBytes());
                    if (chPool.Count > 0) File.WriteAllBytes(Path.Combine(saveProfiles, CharName(ch) + ".character.profile"), characterProfiles[chPlayers[0]].ToBytes());
                }
                List<List<string>> chGroups = null;
                InputProfile[] chGroupProfiles = null;
                if (chPool.Count > 1 && groupCount > 0)
                {
                    chGroups = Cluster(chPool, playerProfiles, trainSet, train, Math.Min(groupCount, chPool.Count));
                    chGroupProfiles = chGroups.Select(g =>
                    {
                        var gp = new InputProfile { Label = CharName(ch) + " group " + string.Join("+", g) };
                        foreach (var o in g) gp.Merge(playerProfiles[o][train]);
                        return gp;
                    }).ToArray();
                }
                foreach (var p in chPlayers) groupsOf[p] = chGroupProfiles;
                if (ch == characters[0]) { groups = chGroups ?? groups; groupProfiles = chGroupProfiles; }
            }

            if (explore != null)
                return Explore(explore, exploreArg, basePlayers, basePool, characters, trainSet, testSet, playerProfiles, characterProfiles, groupsOf, opt, train, test, seed, frameDelay, output);
            if (eval)
                return Evaluate(basePlayers, basePool, characters, trainSet, testSet, playerProfiles, characterProfiles, groupsOf, opt, train, test, seed,
                                frameDelay, recordedFrames, output, sw, gru ? gruHidden : 0, gruEpochs);
            var baseOpt = opt.Clone();
            baseOpt.Adapt = false; baseOpt.Guard = false; baseOpt.VisibleCost = 0; baseOpt.ChangeMargin = 0; baseOpt.Interpolate = false; baseOpt.Factored = false; baseOpt.GroupWarmup = int.MaxValue;
            var runs = new List<Run>();
            Run R(string p, int lag, int j, string mode, PredictorType Type, string profileOf, int n, string config = "DEFAULT", ProfileOptions o = null) =>
                new Run { Player = p, Lag = lag, Jitter = j, Mode = mode, Type = Type, ProfileOf = profileOf, Train = n, Config = config, Opt = o ?? opt };
            foreach (var p in players)
                foreach (int j in jitters)
                    foreach (int lag in lags)
                        foreach (var Type in predictors)
                            runs.Add(R(p, lag, j, InputPredictors.Name(Type), Type, p, train));
            foreach (var p in players)
            {
                runs.Add(new Run { Player = p, Lag = focusLag, Jitter = jitters.Max(), Mode = "ORACLE", Oracle = true, Config = "DEFAULT" });
                runs.Add(R(p, 0, 0, "STANDARD", PredictorType.Standard, null, 0));
                runs.Add(R(p, focusLag, jitter, "OWN", PredictorType.Player, p, train, "BASE", baseOpt));
                foreach (var q in players)
                    if (q != p) runs.Add(R(p, focusLag, jitter, "CROSS", PredictorType.Player, q, train, "BASE", baseOpt));
                foreach (int n in curve.Prepend(0))
                    if (n != train)
                    {
                        runs.Add(R(p, focusLag, jitter, "CURVE", PredictorType.Player, p, n));
                        runs.Add(R(p, focusLag, jitter, "CURVE", PredictorType.PlayerCharacter, p, n));
                    }
            }
            var ablation = new List<(string name, ProfileOptions o)>();
            {
                var a = baseOpt.Clone(); ablation.Add(("0.1.18 predictor", a));
                a = a.Clone(); a.Adapt = opt.Adapt; a.MatchWeight = opt.MatchWeight; ablation.Add(("+ 1a. in-match learning", a));
                a = a.Clone(); a.Guard = opt.Guard; ablation.Add(("+ 1b. fallback to STANDARD", a));
                if (groupProfiles != null) { a = a.Clone(); a.GroupWarmup = opt.GroupWarmup; ablation.Add(("+ 2. nearest group", a)); }
                var beforeInterpolation = a;
                if (opt.Interpolate) { a = a.Clone(); a.Interpolate = true; a.BackoffWeight = opt.BackoffWeight; ablation.Add(("+ 4a. interpolated choice", a)); }
                if (opt.Factored) { a = a.Clone(); a.Factored = true; ablation.Add(("+ 4b. factored choice", a)); }
                if (opt.VisibleCost > 0 || opt.ChangeMargin > 0) { a = a.Clone(); a.VisibleCost = opt.VisibleCost; a.ChangeMargin = opt.ChangeMargin; ablation.Add(("+ 3. cost-aware choice", a)); }
                var v = beforeInterpolation.Clone(); v.VisibleCost = 8; ablation.Add((VariantPrefix + "3. visible cost 8 (no 4a)", v));
                v = beforeInterpolation.Clone(); v.ChangeMargin = 50; ablation.Add((VariantPrefix + "3. change margin 50% (no 4a)", v));
                if (!opt.Factored) { v = a.Clone(); v.Factored = true; ablation.Add((VariantPrefix + "4b. factored choice", v)); }
            }
            var named = players.Where(p => !IsGen(p)).ToList();
            foreach (var (name, o) in ablation)
                foreach (var p in players)
                {
                    runs.Add(R(p, focusLag, jitter, "ABL", PredictorType.Player, p, train, name, o));
                    runs.Add(R(p, focusLag, jitter, "ABL", PredictorType.PlayerCharacter, p, train, name, o));
                    runs.Add(R(p, focusLag, jitter, "ABL", PredictorType.PlayerCharacter, p, 0, name, o));
                    if (named.Contains(p))
                        foreach (var q in named)
                            if (q != p) runs.Add(R(p, focusLag, jitter, "ABLWRONG", PredictorType.Player, q, train, name, o));
                }

            Console.Error.WriteLine($"emulating {runs.Count * test} match replays...");
            int done = 0;
            Parallel.ForEach(runs, r =>
            {
                var total = new RollbackStats();
                foreach (var m in testSet[r.Player])
                {
                    int remote = m.Side;
                    InputProfile prof = r.ProfileOf == null || r.Train <= 0 ? null : playerProfiles[r.ProfileOf][r.Train];
                    IInputPredictor pred = r.Oracle
                        ? new OraclePredictor(m.Inputs[remote])
                        : InputPredictors.Create(r.Type, prof, characterProfiles[r.Player], r.Opt,
                                                 r.Opt.GroupWarmup == int.MaxValue ? null : groupProfiles);
                    var arrival = RollbackEmulator.Arrivals(m.Frames, r.Lag, r.Jitter, m.Seed);
                    total.Add(RollbackEmulator.Run(m.Settings, m.Inputs, m.Frames, remote, pred, arrival));
                    if (pred is ProfilePredictor pp)
                    {
                        r.FramesLearned += pp.FramesLearned;
                        r.FramesOnStandard += pp.FramesOnStandard;
                        r.Missed += pp.MissedChanges; r.False += pp.FalseChanges; r.Wrong += pp.WrongChanges;
                        if (groupProfiles != null && IsGen(r.Player) && r.Opt.GroupWarmup != int.MaxValue && r.Type != PredictorType.Player)
                        {
                            r.GroupChoices++;
                            if (pp.ActiveGroup >= 0 && Majority(groups[pp.ActiveGroup]) == Archetype(r.Player)) r.GroupRight++;
                            if (pp.ActiveGroup < 0) r.GroupWhole++;
                        }
                    }
                }
                r.Stats = total;
                int d = System.Threading.Interlocked.Increment(ref done);
                if (d % 500 == 0) Console.Error.WriteLine($"  {d}/{runs.Count}");
            });
            sw.Stop();

            string report = Report(players, pool, groups, ablation.Select(a => a.name).ToList(), predictors, lags, focusLag, jitters,
                                   train, test, curve, seed, recordedFrames, opt, playerProfiles, runs, sw.Elapsed);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            File.WriteAllText(output, report);
            Console.WriteLine(report);
            int desyncs = runs.Sum(r => r.Stats.Desyncs);
            Console.Error.WriteLine($"{runs.Count * test} replays in {sw.Elapsed.TotalSeconds:0.0} s -> {output}" + (desyncs > 0 ? $"  ** {desyncs} DESYNCS **" : ""));
            return desyncs > 0 ? 1 : 0;
        }

        sealed class Run
        {
            public string Player, Mode, ProfileOf;
            public int Lag, Jitter, Train;
            public PredictorType Type;
            public bool Oracle;
            public string Config;
            public ProfileOptions Opt;
            public RollbackStats Stats;
            public long FramesLearned, FramesOnStandard;
            public long Missed, False, Wrong;
            public int GroupChoices, GroupRight, GroupWhole;
        }

        const string VariantPrefix = "variant: ";
        static readonly string[] ArchetypeNames = { "RUSHDOWN", "ZONER", "TURTLE", "SHIMMY", "MASHER" };
        static bool IsGen(string p) => p != null && p.StartsWith("GEN", StringComparison.Ordinal);
        static int Archetype(string gen) => (int.Parse(gen.Substring(3), CultureInfo.InvariantCulture) - 1) % 5;
        static int Majority(List<string> g) => g.GroupBy(Archetype).OrderByDescending(x => x.Count()).ThenBy(x => x.Key).First().Key;
        static List<List<string>> Cluster(List<string> pool, Dictionary<string, Dictionary<int, InputProfile>> profiles,
                                      Dictionary<string, List<Match>> trainSet, int train, int k)
        {
            int n = pool.Count, sample = Math.Min(3, train);
            var e = new double[n, n];
            Parallel.For(0, n, i =>
            {
                var pred = new ProfilePredictor("x", profiles[pool[i]][train], null, null, ProfileOptions.Baseline(), false);
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    long gain = 0, frames = 0;
                    foreach (var m in trainSet[pool[j]].Take(sample))
                    {
                        var inp = m.Inputs[m.Side];
                        int prev = InputProfile.NoSymbol, cur = Situation.Relative(InputProfile.Symbol(inp[0]), m.Situations[0]), run = 1;
                        for (int f = 1; f < m.Frames; f++)
                        {
                            int next = Situation.Relative(InputProfile.Symbol(inp[f]), m.Situations[f]);
                            gain += (pred.Best(m.Situations[f], prev, cur, run) == next ? 1 : 0) - (cur == next ? 1 : 0);
                            frames++;
                            InputProfile.Advance(ref prev, ref cur, ref run, next);
                        }
                    }
                    e[i, j] = frames == 0 ? 0 : (double)gain / frames;
                }
            });
            var clusters = Enumerable.Range(0, n).Select(i => new List<int> { i }).ToList();
            while (clusters.Count > k)
            {
                int bi = 0, bj = 1; double best = double.MinValue;
                for (int a = 0; a < clusters.Count; a++)
                    for (int b = a + 1; b < clusters.Count; b++)
                    {
                        double s = 0;
                        foreach (int x in clusters[a]) foreach (int y in clusters[b]) s += (e[x, y] + e[y, x]) / 2;
                        s /= clusters[a].Count * clusters[b].Count;
                        if (s > best) { best = s; bi = a; bj = b; }
                    }
                clusters[bi].AddRange(clusters[bj]);
                clusters.RemoveAt(bj);
            }
            return clusters.Select(c => c.OrderBy(x => x).Select(x => pool[x]).ToList()).ToList();
        }

        static IFighterAI CreateAi(string name) => PersonaAi.Create(name) ?? AiRegistry.Create(name);

        static int CharacterId(string name)
        {
            foreach (int c in new[] { Characters.Zen, Characters.Garnet, Characters.Lud, Characters.Nez })
                if (Characters.Get(c).Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return c;
            return -1;
        }

        static Match Record(string player, string opponent, int side, int seed, int character = Characters.Zen, int opponentCharacter = Characters.Zen)
        {
            var settings = new MatchSettings
            {
                Seed = seed,
                P1Character = side == 0 ? character : opponentCharacter,
                P2Character = side == 0 ? opponentCharacter : character,
            };
            var g = FightGame.Create(settings);
            var ais = new IFighterAI[2];
            ais[side] = CreateAi(player);
            ais[1 - side] = CreateAi(opponent);
            ais[0].Reset(0, seed);
            ais[1].Reset(1, seed);
            var inputs = new[] { new List<ushort>(12000), new List<ushort>(12000) };
            var sits = new List<ushort>(12000);
            var extras = new List<uint>(12000);
            var s = g.State;
            while (!g.IsFinished)
            {
                sits.Add((ushort)Situation.Of(s, side));
                extras.Add(Feat.Of(s, side));
                ushort a = (ushort)InputProfile.Symbol(ais[0].Decide(s));
                ushort b = (ushort)InputProfile.Symbol(ais[1].Decide(s));
                inputs[0].Add(a);
                inputs[1].Add(b);
                g.Step(a, b);
            }
            return new Match
            {
                Player = player,
                Opponent = opponent,
                Side = side,
                Seed = seed,
                Settings = settings,
                Character = character,
                OpponentCharacter = opponentCharacter,
                Inputs = new[] { inputs[0].ToArray(), inputs[1].ToArray() },
                Situations = sits.ToArray(),
                Extra = extras.ToArray(),
                Frames = sits.Count,
            };
        }
        static void Profile(Dictionary<string, List<Match>> trainSet, List<string> players, int train,
                    out Dictionary<string, Dictionary<int, InputProfile>> profiles, int[] only = null)
        {
            profiles = new Dictionary<string, Dictionary<int, InputProfile>>();
            var result = profiles;
            var arr = players.ToArray();
            var built = new Dictionary<int, InputProfile>[arr.Length];
            Parallel.For(0, arr.Length, i =>
            {
                var byCount = new Dictionary<int, InputProfile>();
                var running = new InputProfile();
                var list = trainSet[arr[i]];
                for (int n = 1; n <= train; n++)
                {
                    var m = list[n - 1];
                    running.AddStream(m.Inputs[m.Side], m.Situations, m.Frames);
                    if (only != null && Array.IndexOf(only, n) < 0) continue;
                    var snapshot = new InputProfile { Label = $"{arr[i]}, {n} matches" };
                    snapshot.Merge(running);
                    byCount[n] = snapshot;
                }
                built[i] = byCount;
            });
            for (int i = 0; i < arr.Length; i++) result[arr[i]] = built[i];
        }
        static string Pct(double x) => (x * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
        static string F(double x, string fmt = "0.0") => double.IsFinite(x) ? x.ToString(fmt, CultureInfo.InvariantCulture) : "-";
        static double Over(double a, double b) => b > 0 ? a / b : double.NaN;
        static string Change(double now, double baseline) =>
            baseline <= 0 ? "-" : ((now - baseline) / baseline * 100).ToString("+0;-0;0", CultureInfo.InvariantCulture) + "%";

        static RollbackStats Sum(IEnumerable<Run> rs)
        {
            var t = new RollbackStats();
            foreach (var r in rs) t.Add(r.Stats);
            return t;
        }

        static string Report(List<string> players, List<string> pool, List<List<string>> groups, List<string> ablation,
                             List<PredictorType> predictors, List<int> lags, int focusLag, List<int> jitters,
                             int train, int test, List<int> curve, int seed, long recordedFrames, ProfileOptions opt,
                             Dictionary<string, Dictionary<int, InputProfile>> playerProfiles, List<Run> runs, TimeSpan elapsed)
        {
            var sb = new StringBuilder();
            var modes = predictors.Select(InputPredictors.Name).ToList();
            var personas = players.Where(p => !Controls.Contains(p) && !IsGen(p)).ToList();
            var gens = players.Where(IsGen).ToList();
            var named = players.Where(p => !IsGen(p)).ToList();
            int jitter = jitters[0];
            Run MainJ(string p, int lag, int j, string mode) =>
                runs.First(r => r.Config == "DEFAULT" && r.Player == p && r.Lag == lag && r.Jitter == j && r.Mode == mode && r.Train == train && r.ProfileOf == p);
            double Own(string p) => runs.First(r => r.Player == p && r.Mode == "OWN").Stats.RollbacksPerMinute;
            Run Main(string p, int lag, string mode) => MainJ(p, lag, jitter, mode);

            sb.AppendLine("# Rollback prediction experiments");
            sb.AppendLine();
            sb.AppendLine($"Game version **{FightGame.DFIRVersion}**. ZEN vs ZEN only. Generated by `dotnet run -c Release --project Tools/RollbackLab` " +
                          $"(seed {seed}); seeded, so it is reproducible. Method and research questions: " +
                          "[RESEARCH_PLAN_PREDICTIVE_ROLLBACK.md](RESEARCH_PLAN_PREDICTIVE_ROLLBACK.md).");
            sb.AppendLine();
            sb.AppendLine($"* **Players:** {string.Join(", ", players)}. Each recorded {train} training and {test} test matches " +
                          $"against the other players in turn ({recordedFrames:N0} frames in all, {elapsed.TotalSeconds:0} s for the whole run).");
            if (pool.Count > 0)
                sb.AppendLine($"* **Character pool:** {pool.Count} more generated players ({pool[0]}..{pool[pool.Count - 1]}, " +
                              $"{Math.Min(pool.Count, 5)} archetypes), {train} training matches each against the test players. They only build the " +
                              "ZEN character profile and are never tested, so the character profile has seen none of the test players.");
            sb.AppendLine("* **Prediction modes** (the guess for the remote player's inputs that have not arrived yet):");
            sb.AppendLine("  * STANDARD: GGPO's rule, the last received input is repeated.");
            sb.AppendLine("  * PLAYER: the remote player's own profile, from their training matches.");
            sb.AppendLine(pool.Count > 0
                ? $"  * PLAYER+CHARACTER: the player's profile blended with the ZEN character profile (from the {pool.Count}-player character pool), which takes over where the player's own data is thin."
                : "  * PLAYER+CHARACTER: the player's profile blended with a ZEN profile of every *other* player (leave-one-out), which takes over where the player's own data is thin.");
            sb.AppendLine($"  * CHARACTER: the ZEN profile alone (diagnostic). Blend rule for PLAYER+CHARACTER: {opt.Blend.ToString().ToUpperInvariant()}, prior strength {opt.BlendK}.");
            sb.AppendLine("* **Predictor settings** (`ProfileOptions`; the ablation table below adds them one at a time): " +
                          $"in-match learning {(opt.Adapt ? $"on (weight {opt.MatchWeight})" : "off")}; " +
                          $"fallback to STANDARD {(opt.Guard ? $"on ({opt.GuardWindow}-frame window, margin {opt.GuardMargin})" : "off")}; " +
                          $"cost-aware choice {(opt.VisibleCost > 0 ? $"on (visible cost {opt.VisibleCost})" : "off")}; " +
                          (groups.Count > 0 ? $"{groups.Count} character groups, chosen after {opt.GroupWarmup} frames." : "no character groups."));
            sb.AppendLine($"* **Lag** = frames the peer runs ahead of the inputs it has received (one-way latency minus frame delay). " +
                          $"At frame delay 2: GOOD ≈ 0, AVERAGE ≈ 1, POOR ≈ 3, BAD ≈ 5–6. " +
                          $"Jitter: each input arrives 0..J frames later still (in order); J = {string.Join(", ", jitters)}. Tables other than the first use J = {jitter}.");
            sb.AppendLine("* **Measured on the test matches only**, replayed through `RollbackEmulator` (GGPO's prediction and rollback, " +
                          "frame by frame) from the opponent's machine.");
            sb.AppendLine();

            // ---- Validity.
            sb.AppendLine("## Validity checks");
            sb.AppendLine();
            int desyncs = runs.Sum(r => r.Stats.Desyncs), matches = runs.Sum(r => r.Stats.Matches);
            var oracle = Sum(runs.Where(r => r.Mode == "ORACLE"));
            var lag0 = Sum(runs.Where(r => r.Lag == 0 && r.Mode == "STANDARD" && r.ProfileOf == null));
            sb.AppendLine("| Check | Expected | Result |");
            sb.AppendLine("|---|---|---|");
            sb.AppendLine($"| Every emulated replay ends in the same state as a straight replay | 0 desyncs | {desyncs} desyncs in {matches:N0} replays |");
            sb.AppendLine($"| ORACLE (guesses the true input) at lag {focusLag}, jitter {jitters.Max()} | 0 rollbacks | {oracle.Rollbacks} rollbacks, {oracle.GuessedFrames:N0} guessed frames |");
            sb.AppendLine($"| STANDARD at lag 0 (inputs always on time) | 0 rollbacks | {lag0.Rollbacks} rollbacks |");
            foreach (var c in players.Where(Controls.Contains).Where(_ => predictors.Contains(PredictorType.Player)))
            {
                var st = Main(c, focusLag, "STANDARD").Stats;
                var pl = Main(c, focusLag, "PLAYER").Stats;
                string expect = c == "METRONOME" ? "PLAYER removes most rollbacks" : "PLAYER within a few % of STANDARD (nothing to learn)";
                sb.AppendLine($"| {c} control, lag {focusLag} | {expect} | STANDARD {F(st.RollbacksPerMinute)}/min, PLAYER {F(pl.RollbacksPerMinute)}/min ({Change(pl.RollbacksPerMinute, st.RollbacksPerMinute)}) |");
            }
            int ownBest = 0;
            var exceptions = new List<string>();
            foreach (var p in players)
            {
                double own = Own(p);
                var better = runs.Where(r => r.Player == p && r.Mode == "CROSS" && r.Stats.RollbacksPerMinute < own)
                                 .OrderBy(r => r.Stats.RollbacksPerMinute).FirstOrDefault();
                if (better == null) ownBest++;
                else exceptions.Add($"{p}: {better.ProfileOf}'s profile {F(better.Stats.RollbacksPerMinute)} vs own {F(own)}");
            }
            sb.AppendLine($"| A player's own profile predicts them better than anyone else's profile (0.1.18 predictor, raw profiles) | {players.Count} of {players.Count} players | {ownBest} of {players.Count}" +
                          (exceptions.Count > 0 ? " (" + string.Join("; ", exceptions) + ")" : "") + " |");
            if (gens.Count > 1)
            {
                double own = 0, same = 0, other = 0; int nSame = 0, nOther = 0;
                foreach (var t in gens)
                {
                    own += Own(t);
                    foreach (var r in runs.Where(r => r.Player == t && r.Mode == "CROSS" && IsGen(r.ProfileOf)))
                    {
                        if (Archetype(r.ProfileOf) == Archetype(t)) { same += r.Stats.RollbacksPerMinute; nSame++; }
                        else { other += r.Stats.RollbacksPerMinute; nOther++; }
                    }
                }
                sb.AppendLine($"| Generated players: own profile < a same-archetype player's profile < an other-archetype player's profile | increasing | " +
                              $"{F(own / gens.Count)} < {F(nSame == 0 ? 0 : same / nSame)} < {F(nOther == 0 ? 0 : other / nOther)} rollbacks/min |");
            }
            if (groups.Count > 0)
            {
                int pure = groups.Sum(g => g.Count(x => Archetype(x) == Majority(g)));
                sb.AppendLine($"| Character groups (clustered by how well profiles predict each other, archetypes not used) contain one archetype each | " +
                              $"{pool.Count} of {pool.Count} players in their group's archetype | {pure} of {pool.Count}: " +
                              string.Join("; ", groups.Select(g => $"{string.Join("+", g)} ({string.Join("/", g.Select(Archetype).Distinct().Select(a => ArchetypeNames[a]))})")) + " |");
                var gr = runs.Where(r => r.Config == "DEFAULT" && r.Mode == "CURVE" && r.Train == 0 && r.Type == PredictorType.PlayerCharacter && r.GroupChoices > 0).ToList();
                int choices = gr.Sum(r => r.GroupChoices), right = gr.Sum(r => r.GroupRight), whole = gr.Sum(r => r.GroupWhole);
                if (choices > 0)
                    sb.AppendLine($"| New generated players (no data of their own): the group in use at the end of a match is their archetype's | most matches | " +
                                  $"{right} of {choices} ({Pct((double)right / choices)}); whole profile kept in {whole} |");
            }
            {
                var wrongBase = runs.Where(r => r.Mode == "ABLWRONG" && r.Config == ablation[0]).ToList();
                var wrongFull = runs.Where(r => r.Mode == "ABLWRONG" && r.Config == ablation.Last(n => !n.StartsWith(VariantPrefix))).ToList();
                if (wrongFull.Count > 0)
                {
                    double Ratio(Run r) => Over(r.Stats.RollbacksPerMinute, Main(r.Player, focusLag, "STANDARD").Stats.RollbacksPerMinute);
                    var wb = wrongBase.OrderByDescending(Ratio).First();
                    var wf = wrongFull.OrderByDescending(Ratio).First();
                    sb.AppendLine($"| Someone else's profile (named players, all {wrongFull.Count} pairs): worst case against STANDARD | " +
                                  $"close to STANDARD with the fallback | 0.1.18: ×{F(Ratio(wb), "0.00")} ({wb.ProfileOf} on {wb.Player}); now: ×{F(Ratio(wf), "0.00")} ({wf.ProfileOf} on {wf.Player}) |");
                }
            }
            sb.AppendLine();
            sb.AppendLine("## Results by lag (all players)");
            sb.AppendLine();
            sb.AppendLine("Rollbacks/min and re-simulated frames/s are the CPU cost; visible rollbacks (a fighter jumps or changes " +
                          "animation when the correction lands), the mean position jump and ghost hits (a hit shown that did not " +
                          "happen, or the reverse) are what the player sees. Change is against STANDARD at the same lag.");
            sb.AppendLine();
            sb.AppendLine("| Lag | Jitter | Mode | Rollbacks / min | Change | Mean length (frames) | Resim frames / s | Wrong guesses | Visible rollbacks / min | Mean jump (px) | Ghost hits / min |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
            foreach (int j in jitters)
                foreach (int lag in lags.Where(l => l > 0))
                {
                    double baseRate = Sum(players.Select(p => MainJ(p, lag, j, "STANDARD"))).RollbacksPerMinute;
                    foreach (var mode in modes)
                    {
                        var t = Sum(players.Select(p => MainJ(p, lag, j, mode)));
                        sb.AppendLine($"| {lag} | {j} | {mode} | {F(t.RollbacksPerMinute)} | {(mode == "STANDARD" ? "" : Change(t.RollbacksPerMinute, baseRate))} | {F(t.MeanRollback, "0.00")} | " +
                                      $"{F(t.ResimFramesPerSecond, "0.00")} | {Pct(t.WrongGuessRate)} | {F(t.VisibleRollbacksPerMinute)} | {F(t.MeanPop)} | {F(t.GhostHitsPerMinute, "0.00")} |");
                    }
                }
            sb.AppendLine();
            if (ablation.Count > 1)
            {
                sb.AppendLine($"## What each improvement adds (lag {focusLag}, jitter {jitter})");
                sb.AppendLine();
                sb.AppendLine("Each row adds one improvement to the row above. *Known player*: PLAYER+CHARACTER with the player's " +
                              $"{train}-match profile, all players. *New player*: PLAYER+CHARACTER with no profile of their own " +
                              "(generated players, the realistic cold start). *Wrong profile*: PLAYER with another named player's " +
                              "profile, mean and worst ratio to STANDARD. Visible = rollbacks the player can see.");
                sb.AppendLine();
                sb.AppendLine("| Predictor | Known player: rollbacks / min | visible / min | New player: rollbacks / min | visible / min | Wrong profile: mean ×STANDARD | worst × | Frames on fallback |");
                sb.AppendLine("|---|---|---|---|---|---|---|---|");
                double stAll = Sum(players.Select(p => Main(p, focusLag, "STANDARD"))).RollbacksPerMinute;
                double stAllV = Sum(players.Select(p => Main(p, focusLag, "STANDARD"))).VisibleRollbacksPerMinute;
                double stGen = gens.Count == 0 ? 0 : Sum(gens.Select(p => Main(p, focusLag, "STANDARD"))).RollbacksPerMinute;
                double stGenV = gens.Count == 0 ? 0 : Sum(gens.Select(p => Main(p, focusLag, "STANDARD"))).VisibleRollbacksPerMinute;
                sb.AppendLine($"| STANDARD | {F(stAll)} | {F(stAllV)} | {(gens.Count == 0 ? "-" : F(stGen))} | {(gens.Count == 0 ? "-" : F(stGenV))} | ×1.00 | ×1.00 | - |");
                foreach (var name in ablation)
                {
                    var known = runs.Where(r => r.Config == name && r.Mode == "ABL" && r.Type == PredictorType.PlayerCharacter && r.Train == train).ToList();
                    var cold = runs.Where(r => r.Config == name && r.Mode == "ABL" && r.Type == PredictorType.PlayerCharacter && r.Train == 0 && IsGen(r.Player)).ToList();
                    var wrong = runs.Where(r => r.Config == name && r.Mode == "ABLWRONG").ToList();
                    var k = Sum(known);
                    var c = Sum(cold);
                    var ratios = wrong.Select(r => Over(r.Stats.RollbacksPerMinute, Main(r.Player, focusLag, "STANDARD").Stats.RollbacksPerMinute))
                                      .Where(double.IsFinite).ToList();
                    long learnedFrames = known.Concat(cold).Concat(wrong).Sum(r => r.FramesLearned);
                    long onStd = known.Concat(cold).Concat(wrong).Sum(r => r.FramesOnStandard);
                    sb.AppendLine($"| {name} | {F(k.RollbacksPerMinute)} ({Change(k.RollbacksPerMinute, stAll)}) | {F(k.VisibleRollbacksPerMinute)} ({Change(k.VisibleRollbacksPerMinute, stAllV)}) | " +
                                  (gens.Count == 0 ? "- | - | " : $"{F(c.RollbacksPerMinute)} ({Change(c.RollbacksPerMinute, stGen)}) | {F(c.VisibleRollbacksPerMinute)} ({Change(c.VisibleRollbacksPerMinute, stGenV)}) | ") +
                                  (ratios.Count == 0 ? "- | - | " : $"×{F(ratios.Average(), "0.00")} | ×{F(ratios.Max(), "0.00")} | ") +
                                  (learnedFrames == 0 ? "-" : Pct((double)onStd / learnedFrames)) + " |");
                }
                sb.AppendLine();
            }
            if (predictors.Contains(PredictorType.PlayerCharacter))
            {
                var known = players.Select(p => Main(p, focusLag, "PLAYER+CHARACTER")).Where(r => r.Missed + r.False + r.Wrong > 0).ToList();
                if (known.Count > 0)
                {
                    long mi = known.Sum(r => r.Missed), fa = known.Sum(r => r.False), wr = known.Sum(r => r.Wrong), all = mi + fa + wr;
                    sb.AppendLine($"## What the predictor still gets wrong (PLAYER+CHARACTER, known players, lag {focusLag})");
                    sb.AppendLine();
                    sb.AppendLine("Its one-frame-ahead mistakes (at a steady lag each one is a rollback), by Type:");
                    sb.AppendLine();
                    sb.AppendLine("| Type | Share | Meaning |");
                    sb.AppendLine("|---|---|---|");
                    sb.AppendLine($"| Missed change | {Pct((double)mi / all)} | kept the current input, the player changed it (a decision or timing it did not see coming) |");
                    sb.AppendLine($"| False change | {Pct((double)fa / all)} | predicted a change, the player kept the input (usually a timing error: the change came later) |");
                    sb.AppendLine($"| Wrong change | {Pct((double)wr / all)} | predicted a change, the player changed to something else (picked the wrong option) |");
                    sb.AppendLine();
                }
            }
            sb.AppendLine($"## Rollbacks per minute by player (lag {focusLag})");
            sb.AppendLine();
            sb.Append("| Player | ").Append(string.Join(" | ", modes)).AppendLine(" | Best vs STANDARD |");
            sb.Append("|---|").Append(string.Concat(modes.Select(_ => "---|"))).AppendLine("---|");
            foreach (var p in players)
            {
                double st = Main(p, focusLag, "STANDARD").Stats.RollbacksPerMinute;
                var vals = modes.Select(m => Main(p, focusLag, m).Stats.RollbacksPerMinute).ToList();
                sb.Append($"| {p}{(Controls.Contains(p) ? " (control)" : "")} | ").Append(string.Join(" | ", vals.Select(v => F(v))))
                  .AppendLine($" | {Change(vals.Min(), st)} |");
            }
            sb.AppendLine();

            sb.AppendLine($"Visible rollbacks per minute (lag {focusLag}):");
            sb.AppendLine();
            sb.Append("| Player | ").Append(string.Join(" | ", modes)).AppendLine(" |");
            sb.Append("|---|").AppendLine(string.Concat(modes.Select(_ => "---|")));
            foreach (var p in players)
                sb.Append($"| {p} | ").Append(string.Join(" | ", modes.Select(m => F(Main(p, focusLag, m).Stats.VisibleRollbacksPerMinute)))).AppendLine(" |");
            sb.AppendLine();

            // ---- Cross-player.
            sb.AppendLine($"## Is the profile personal? (lag {focusLag}, PLAYER mode)");
            sb.AppendLine();
            sb.AppendLine("Rollbacks per minute when the row player's profile is used to predict the column player, with the 0.1.18 " +
                          "predictor (raw profiles: no in-match learning, no fallback), so it measures the profiles themselves. If profiles " +
                          "capture personal habits, the diagonal (own profile) is the lowest number in each column (**bold** = column best).");
            sb.AppendLine();
            sb.Append("| Profile \\ Player | ").Append(string.Join(" | ", named)).AppendLine(" |");
            sb.Append("|---|").AppendLine(string.Concat(named.Select(_ => "---|")));
            var cell = new Dictionary<(string, string), double>();
            foreach (var target in named)
                foreach (var prof in named)
                    cell[(prof, target)] = prof == target
                        ? Own(target)
                        : runs.First(r => r.Player == target && r.Mode == "CROSS" && r.ProfileOf == prof).Stats.RollbacksPerMinute;
            foreach (var prof in named)
            {
                sb.Append($"| {prof} | ");
                sb.Append(string.Join(" | ", named.Select(t =>
                {
                    double v = cell[(prof, t)];
                    bool best = named.All(o => cell[(o, t)] >= v);
                    return best ? $"**{F(v)}**" : F(v);
                })));
                sb.AppendLine(" |");
            }
            sb.Append("| *STANDARD* | ").Append(string.Join(" | ", named.Select(t => "*" + F(Main(t, focusLag, "STANDARD").Stats.RollbacksPerMinute) + "*"))).AppendLine(" |");
            sb.AppendLine();
            if (curve.Count > 0)
            {
                sb.AppendLine($"## How much player data is needed (lag {focusLag})");
                sb.AppendLine();
                sb.AppendLine("Rollbacks per minute against the number of the player's own matches in their profile. The character profile " +
                              (pool.Count > 0 ? $"always has the character pool's {pool.Count * train} matches" : $"always has every other player's {train} matches") +
                              ". At 0 matches the player profile is only what is learned during the match" +
                              (opt.Adapt ? "." : " (nothing: in-match learning is off, so PLAYER is STANDARD)."));
                sb.AppendLine();
                var curveGroups = new List<(string title, List<string> who)>();
                if (personas.Count > 0) curveGroups.Add(("Hand-made personas and built-in AIs (" + string.Join(", ", personas) + ")", personas));
                if (gens.Count > 0) curveGroups.Add(($"Generated population ({gens.Count} players, 5 archetypes)", gens));
                foreach (var (title, who) in curveGroups)
                {
                    sb.AppendLine($"**{title}**");
                    sb.AppendLine();
                    sb.AppendLine("| Player matches | PLAYER | PLAYER+CHARACTER | Profile size (frames) |");
                    sb.AppendLine("|---|---|---|---|");
                    double st = Sum(who.Select(p => Main(p, focusLag, "STANDARD"))).RollbacksPerMinute;
                    sb.AppendLine($"| STANDARD | {F(st)} | {F(st)} | - |");
                    foreach (int n in curve.Prepend(0))
                    {
                        Func<PredictorType, string> rate = k =>
                        {
                            if (n == train && !predictors.Contains(k)) return "-";
                            return F(Sum(who.Select(p => n == train
                                ? Main(p, focusLag, InputPredictors.Name(k))
                                : runs.First(r => r.Player == p && r.Mode == "CURVE" && r.Type == k && r.Train == n))).RollbacksPerMinute);
                        };
                        long size = n == 0 ? 0 : who.Sum(p => playerProfiles[p][n].Frames) / Math.Max(1, who.Count);
                        sb.AppendLine($"| {n} | {rate(PredictorType.Player)} | {rate(PredictorType.PlayerCharacter)} | {size:N0} |");
                    }
                    sb.AppendLine();
                }
            }

            sb.AppendLine("## Notes");
            sb.AppendLine();
            sb.AppendLine("* **At a constant lag the number of rollbacks does not depend on the lag** (jitter 0 rows). Every wrong guess " +
                          "is corrected by one rollback when that frame arrives, and the frames after it are re-simulated with the new " +
                          "information, so the count equals the number of frames where a one-frame-ahead guess fails. The lag only sets " +
                          "how long each rollback is, and so how far things jump. Jitter lets several inputs arrive together and share one " +
                          "rollback, so it lowers the count and raises the length.");
            sb.AppendLine("* **A good profile leaves fewer but larger corrections:** the mean jump per rollback goes up because the easy, " +
                          "invisible ones (a button release, a held direction) are the ones it removes. The total distance things jump per " +
                          "minute (rollbacks × mean jump) still falls.");
            sb.AppendLine("* **In-match learning is the big improvement for new players** (ablation table). A player with no profile " +
                          "is learned from their own received inputs within the first seconds; that beats any character profile, " +
                          "because it is this player's own timing. It also rescues a wrong profile: the match's own data, weighted " +
                          "higher, soon outvotes it.");
            sb.AppendLine("* **The fallback makes the method safe.** A raw profile of the wrong player can be many times worse than " +
                          "STANDARD (the off-diagonal cells of the matrix, e.g. a zoner's profile on a turtle). With the fallback, the " +
                          "worst case is STANDARD. It scores both guesses on every received input, one frame ahead, which at a steady " +
                          "lag is exactly what decides a rollback, so it needs no tuning per lag.");
            sb.AppendLine("* **The character profile is for new players, and groups make it better.** On its own (CHARACTER mode, " +
                          "which does not learn during the match) switching to the best-fitting group of similar players beats the " +
                          "whole-character profile clearly. With in-match learning on, the group adds little: the player's own data " +
                          "takes over within seconds. The groups are found from the profiles alone; the validity table compares them " +
                          "with the archetypes.");
            sb.AppendLine("* **Cost-aware choice (improvement 3) did not help these players**, so it is off by default (variant rows). " +
                          "Treating \"hold a button\" and \"release it\" as the same picture never changed a decision: the test players' " +
                          "hold-or-release moments have no third option competing. Predicting a change only when clearly more likely " +
                          "trades a little for new players against a little more visible rollbacks for known ones. What is left after the " +
                          "profile are real decisions (an attack, a jump), which are visible whatever is guessed. It may still matter " +
                          "for people.");
            if (pool.Count > 0)
                sb.AppendLine("* **How much it helps depends on who is in the character pool.** At 0 player matches, five different " +
                              "10-player pools (`--pool-start` 20, 500, 1001, 2000, 3000) gave 249–274 rollbacks/min for the generated " +
                              "population against STANDARD's 315 (−21% to −13%). A 20- or 40-player pool was no better than the best 10-player " +
                              "pool (247–270). Leave-one-out over the test players (`--character-pool 0`) gave 247. A character profile is only " +
                              "as good as the players it was built from are typical.");
            sb.AppendLine("* The players are AIs (`PersonaAi`, plus the built-in CPU / FUNDAMENTALS / RANDOM), so these numbers test the " +
                          "method, not how well it would predict people. The personas have deliberately consistent habits.");
            sb.AppendLine("* The profile predictors may use this peer's own (partly predicted) game state, like a GGPO prediction " +
                          "callback would (research plan path A). They are integer-only and deterministic, but they look at recent " +
                          "state, so they are not yet usable through unmodified GGPO (path B).");
            sb.AppendLine("* **Interpolated choice (4a) helps while the player's data is thin.** Blending every context level by how " +
                          "much data it has (Witten-Bell) instead of following the most specific level with 3 observations cuts new " +
                          "players' rollbacks by about a tenth (ablation table) and leaves known players unchanged. A backoff weight " +
                          "of 100% was best (`--backoff-weight`: 25-50% trades new players for fewer visible rollbacks, 200-400% " +
                          "costs known players).");
            sb.AppendLine("* **Factored choice (4b) does not help these players** (variant row): scoring direction and buttons " +
                          "separately trades wrong-option mistakes for missed changes. For known players the wrong option is a real " +
                          "choice between options, not missing data.");
            sb.AppendLine("* **Situation context (`--situation`).** Scheme 2 (0.1.20) adds how soon a busy fighter can act again " +
                          "(within 2 frames or a cancel open / 3–8 / later). On these players it was only ~0.4% better than scheme 1 " +
                          "(PLAYER 124.3 → 123.8 rollbacks/min at lag 3). The rollout already sees the moment a fighter becomes free " +
                          "on its own predicted timeline. Knowing it in advance helps only for inputs pressed before control returns " +
                          "(buffering), which people do and these AIs do not.");
            sb.AppendLine("* **Real GGPO gives the same numbers.** With the DFIR GGPO fork (docs/GGPO_FORK.md), two real GGPO peers " +
                          "replaying a recorded match roll back exactly as often as `RollbackEmulator` on the same inputs " +
                          "(`GgpoPredictionTests`: 1,353 and 1,353 with STANDARD, 13 and 13 with a PLAYER profile).");
            sb.AppendLine("* The player profiles are built before the test matches; during a match only the match's own profile grows " +
                          "(in-match learning), and it starts empty for every match.");
            return sb.ToString();
        }
    }
}


