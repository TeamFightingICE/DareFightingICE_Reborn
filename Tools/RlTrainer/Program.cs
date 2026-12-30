// Program.cs
// Reinforcement learning trainer for the game simulation.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DFIR.Core.AI;
using DFIR.Core.AI.Rl;
using DFIR.Core.Sim;

namespace DFIR.RlTrainer
{
    static class Program
    {
        // PPO
        const float Gamma = 0.99f, Lambda = 0.95f, ClipEps = 0.2f, ValueCoef = 0.5f, MaxGradNorm = 0.5f;
        const int Epochs = 4, MinibatchSize = 4096;

        static int Main(string[] args)
        {
            var o = new Options();
            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("missing value after " + args[i]);
                    switch (args[i])
                    {
                        case "--minutes": o.Minutes = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--iterations": o.Iterations = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--envs": o.Envs = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--frames": o.Frames = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--out": o.Out = Next(); break;
                        case "--resume": o.Resume = Next(); break;
                        case "--hidden": o.Hidden = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--lr": o.Lr = float.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--seed": o.Seed = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--log": o.Log = Next(); break;
                        case "--exploit": o.Exploit = Next(); break;
                        case "--eval": o.Eval = Next(); break;
                        case "--vs": o.Vs = Next(); break;
                        case "--focus":
                            {
                                var parts = Next().Split(':');
                                o.Focus = -1;
                                for (int c = 0; c < Characters.Count; c++)
                                    if (string.Equals(Characters.Get(c).Name, parts[0], StringComparison.OrdinalIgnoreCase)) o.Focus = c;
                                if (o.Focus < 0) { Console.Error.WriteLine("unknown character " + parts[0]); return 2; }
                                if (parts.Length > 1) o.FocusPercent = int.Parse(parts[1], CultureInfo.InvariantCulture);
                                break;
                            }
                        case "--explore-throws": o.ExploreThrows = float.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--grab-bonus": o.GrabBonus = float.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--matches": o.Matches = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        default: Console.Error.WriteLine("unknown option " + args[i]); return 2;
                    }
                }
            }
            catch (Exception e) when (e is ArgumentException || e is FormatException || e is OverflowException)
            {
                Console.Error.WriteLine("Error: " + e.Message);
                return 2;
            }
            string bad = !(o.Minutes > 0) ? "--minutes must be above 0"
           : o.Iterations < 1 ? "--iterations must be at least 1"
           : o.Envs < 1 || o.Frames < 1 ? "--envs and --frames must be at least 1"
           : o.Hidden < 1 || o.Hidden > 4096 ? "--hidden must be 1..4096"
           : !(o.Lr > 0) ? "--lr must be above 0"
           : !(o.ExploreThrows >= 0 && o.ExploreThrows <= 1) ? "--explore-throws must be 0..1"
           : !(o.GrabBonus >= 0) ? "--grab-bonus must be 0 or more"
           : o.FocusPercent < 0 || o.FocusPercent > 100 ? "--focus percent must be 0..100"
           : o.Matches < 1 ? "--matches must be at least 1"
           : null;
            if (bad != null) { Console.Error.WriteLine("Error: " + bad); return 2; }
            if (o.Eval != null) return Evaluate(o);
            if (o.Out == null) o.Out = o.Exploit != null ? "Tools/RlTrainer/exploiter.bytes" : "Assets/Resources/AI/rl_policy.bytes";
            if (o.Log == null) o.Log = o.Exploit != null ? "Tools/RlTrainer/exploit_run.csv" : "Tools/RlTrainer/last_run.csv";
            return new Trainer(o).Run();
        }

        internal sealed class Options
        {
            public double Minutes = 60;
            public int Iterations = int.MaxValue, Envs = 96, Frames = 2400, Hidden = 128, Seed = 1, Matches = 25;
            public float Lr = 3e-4f, GrabBonus = 0.3f, ExploreThrows = 0.15f;
            public int Focus = -1, FocusPercent = 40;
            public string Out, Resume, Log, Exploit, Eval, Vs;
        }
        static IFighterAI MakeOpponent(string vs, byte[] bytes = null)
        {
            if (bytes != null || File.Exists(vs))
                return new RlAi(RlNetwork.Load(bytes ?? File.ReadAllBytes(vs)), "RL-" + Path.GetFileNameWithoutExtension(vs));
            var ai = AiRegistry.Create(vs);
            if (ai == null) throw new ArgumentException("unknown AI " + vs);
            return ai;
        }

        static int Evaluate(Options o)
        {
            if (File.Exists(o.Eval)) Console.WriteLine($"{o.Eval}: {RlNetwork.Load(File.ReadAllBytes(o.Eval)).Info}");
            if (o.Vs == null) { Console.Error.WriteLine("--vs NAME required"); return 2; }
            foreach (string name in new[] { o.Eval, o.Vs })
                if (!File.Exists(name) && !AiRegistry.Contains(name)) { Console.Error.WriteLine("unknown AI or policy file " + name); return 2; }
            int n = Characters.Count;
            var won = new int[n, n];
            var lost = new int[n, n];
            var sw = Stopwatch.StartNew();
            var jobs = new List<(int c1, int c2, int seed, bool rlFirst)>();
            for (int a = 0; a < n; a++)
                for (int b = 0; b < n; b++)
                    for (int m = 0; m < o.Matches; m++)
                        for (int side = 0; side < 2; side++) jobs.Add((a, b, 1000 + m * 7 + a * 131 + b * 17, side == 0));
            object gate = new object();
            byte[] evalBytes = File.Exists(o.Eval) ? File.ReadAllBytes(o.Eval) : null;
            byte[] vsBytes = File.Exists(o.Vs) ? File.ReadAllBytes(o.Vs) : null;
            Parallel.ForEach(jobs, j =>
            {
                IFighterAI rl = MakeOpponent(o.Eval, evalBytes), opp = MakeOpponent(o.Vs, vsBytes);
                var p1 = j.rlFirst ? rl : opp;
                var p2 = j.rlFirst ? opp : rl;
                var g = FightGame.Create(new MatchSettings(j.seed, j.rlFirst ? j.c1 : j.c2, j.rlFirst ? j.c2 : j.c1));
                p1.Reset(0, j.seed); p2.Reset(1, j.seed);
                while (!g.IsFinished) { ushort x = p1.Decide(g.State), y = p2.Decide(g.State); g.Step(x, y); }
                int rlIndex = j.rlFirst ? 0 : 1;
                lock (gate)
                {
                    won[j.c1, j.c2] += g.State.RoundWins[rlIndex];
                    lost[j.c1, j.c2] += g.State.RoundWins[1 - rlIndex];
                }
            });
            Console.WriteLine($"{o.Eval} (rows) vs {o.Vs} (columns), round win rate, {jobs.Count} matches in {sw.Elapsed.TotalSeconds:F0} s");
            Console.WriteLine("| " + Path.GetFileName(o.Eval) + " vs " + Path.GetFileName(o.Vs) + " | " +
                              string.Join(" | ", Enumerable.Range(0, n).Select(c => Characters.Get(c).Name.ToUpperInvariant())) + " | all |");
            Console.WriteLine("|---|" + string.Concat(Enumerable.Repeat("---|", n + 1)));
            int tw = 0, tl = 0;
            for (int a = 0; a < n; a++)
            {
                int rw = 0, rlost = 0;
                var cells = new List<string>();
                for (int b = 0; b < n; b++)
                {
                    cells.Add(Pct(won[a, b], lost[a, b]));
                    rw += won[a, b]; rlost += lost[a, b];
                }
                tw += rw; tl += rlost;
                Console.WriteLine($"| **{Characters.Get(a).Name}** | {string.Join(" | ", cells)} | **{Pct(rw, rlost)}** |");
            }
            Console.WriteLine($"Overall: {Path.GetFileName(o.Eval)} wins {Pct(tw, tl)} of decided rounds ({tw}-{tl}).");
            return 0;
        }
        static string Pct(int w, int l) => w + l == 0 ? "-" : (100 * w / (w + l)) + "%";
        enum OppType { Self, Past, Fundamentals, Cpu, Frozen }

        sealed class Sample
        {
            public float[] Obs;
            public bool[] Mask;
            public int Action;
            public float LogProb, Value, Reward;
            public bool Done, Forced;
            public float Advantage, Return;
        }

        sealed class Side
        {
            public bool Learner;
            public RlNetwork Net;
            public IFighterAI Scripted;
            public RlAgent Agent;
            public RlNetwork.Scratch Scratch;
            public List<Sample> Samples = new List<Sample>();
            public int HpMe, HpOpp;
            public bool OppThrown;
            public readonly bool[] ThrowPick = new bool[RlActions.Count];
        }
        sealed class Env
        {
            public FightGame Game;
            public Side[] Sides = new Side[2];
            public OppType Type;
            public Random Rng;
            public int Matches;
            public readonly List<List<Sample>> Finished = new List<List<Sample>>();
        }

        sealed class Trainer
        {
            readonly Options o;
            RlNetwork net;
            readonly List<RlNetwork> pool = new List<RlNetwork>();
            RlNetwork frozen;
            Env[] envs;
            float[] adamM, adamV;
            int adamT;
            readonly int threads = Environment.ProcessorCount;
            int[] roundsWon = new int[5], roundsLost = new int[5];
            float grabBonus;
            float exploreThrows;
            int forcedThrows;
            int grabsLanded;
            public Trainer(Options options) { o = options; }

            public int Run()
            {
                if (o.Exploit != null)
                {
                    frozen = RlNetwork.Load(File.ReadAllBytes(o.Exploit));
                    Console.WriteLine("exploiting " + o.Exploit + " (" + frozen.Info + ")");
                }
                if (o.Resume != null) net = RlNetwork.Load(File.ReadAllBytes(o.Resume));
                else
                {
                    net = RlNetwork.Create(o.Hidden);
                    net.InitRandom(o.Seed);
                }
                if (!net.MatchesGame) { Console.Error.WriteLine("network shape doesn't match the game"); return 1; }
                adamM = new float[net.ParameterCount];
                adamV = new float[net.ParameterCount];
                pool.Add(net.Clone());

                var master = new Random(o.Seed);
                envs = new Env[o.Envs];
                for (int e = 0; e < envs.Length; e++)
                {
                    envs[e] = new Env { Rng = new Random(master.Next()) };
                    NewMatch(envs[e]);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(o.Out)));
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(o.Log)));
                using var log = new StreamWriter(o.Log, false);
                log.WriteLine("iteration,seconds,samples,frames,lr,entropy,kl,clipfrac,value_loss,mean_reward,win_self,win_past,win_fundamentals,win_cpu,win_frozen");
                Console.WriteLine($"network {net.Inputs}-{net.Hidden}-{net.Hidden}-{net.Actions} ({net.ParameterCount} parameters), {o.Envs} envs x {o.Frames} frames, {threads} threads");

                var clock = Stopwatch.StartNew();
                long totalSamples = 0, totalFrames = 0;
                int it = 0;
                while (it < o.Iterations && clock.Elapsed.TotalMinutes < o.Minutes)
                {
                    it++;
                    float progress = o.Iterations != int.MaxValue ? (it - 1) / (float)o.Iterations
              : (float)Math.Min(1.0, clock.Elapsed.TotalMinutes / Math.Max(1e-9, o.Minutes));
                    float lr = o.Lr * (1f - 0.7f * progress);
                    float entropyCoef = 0.02f * (1f - 0.6f * progress);
                    grabBonus = o.GrabBonus * Math.Max(0f, 1f - 2f * progress);
                    exploreThrows = o.ExploreThrows * Math.Max(0f, 1f - 2f * progress);
                    forcedThrows = 0;
                    grabsLanded = 0;
                    Array.Clear(roundsWon, 0, 5); Array.Clear(roundsLost, 0, 5);

                    Parallel.For(0, envs.Length, new ParallelOptions { MaxDegreeOfParallelism = threads }, e => Rollout(envs[e], o.Frames));
                    totalFrames += (long)envs.Length * o.Frames;

                    var batch = new List<Sample>();
                    foreach (var env in envs)
                    {
                        foreach (var t in env.Finished) { ComputeAdvantages(t); batch.AddRange(t); }
                        env.Finished.Clear();
                        foreach (var side in env.Sides)
                            if (side.Learner && side.Samples.Count > 0)
                            {
                                ComputeAdvantages(side.Samples);
                                var last = side.Samples[side.Samples.Count - 1];
                                if (last.Done) { batch.AddRange(side.Samples); side.Samples = new List<Sample>(); continue; }
                                batch.AddRange(side.Samples.Take(side.Samples.Count - 1));
                                side.Samples = new List<Sample> { last };
                            }
                    }
                    totalSamples += batch.Count;
                    float meanReward = batch.Count > 0 ? batch.Average(s => s.Reward) : 0;
                    var forcedS = batch.Where(x => x.Forced).ToList();
                    string forcedInfo = forcedS.Count > 0 ? $"  forcedAdv {forcedS.Average(x => x.Advantage):F3} forcedRew {forcedS.Average(x => x.Reward):F3} allAdv {batch.Average(x => x.Advantage):F3}" : "";
                    var stats = Update(batch, lr, entropyCoef);

                    if (o.Exploit == null && it % 10 == 0)
                    {
                        pool.Add(net.Clone());
                        if (pool.Count > 20) pool.RemoveAt(0);
                    }
                    string W(OppType k) => roundsWon[(int)k] + roundsLost[(int)k] == 0 ? "" :
                        (roundsWon[(int)k] / (double)(roundsWon[(int)k] + roundsLost[(int)k])).ToString("F3", CultureInfo.InvariantCulture);
                    log.WriteLine(string.Join(",", it, clock.Elapsed.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture), batch.Count, totalFrames,
                        lr.ToString("G3", CultureInfo.InvariantCulture), F(stats.entropy), F(stats.kl), F(stats.clip), F(stats.vloss), F(meanReward),
                        W(OppType.Self), W(OppType.Past), W(OppType.Fundamentals), W(OppType.Cpu), W(OppType.Frozen)));
                    log.Flush();
                    if (it % 5 == 1 || it == o.Iterations)
                        Console.WriteLine($"it {it,4}  {clock.Elapsed.TotalMinutes,5:F1} min  samples {batch.Count,6}  entropy {stats.entropy:F2}  kl {stats.kl:F4}  " +
                                          $"vloss {stats.vloss:F3}  win vs past {W(OppType.Past)}  fund {W(OppType.Fundamentals)}  cpu {W(OppType.Cpu)}  frozen {W(OppType.Frozen)}  throws landed {grabsLanded}  forced {forcedThrows}{forcedInfo}");
                    if (it % 10 == 0) Save(it, totalSamples);
                }
                Save(it, totalSamples);
                Console.WriteLine($"done: {it} iterations, {totalSamples:N0} samples, {totalFrames:N0} frames, {clock.Elapsed.TotalMinutes:F1} min -> {o.Out}");
                return 0;
            }

            static string F(float v) => v.ToString("F4", CultureInfo.InvariantCulture);

            void Save(int it, long samples)
            {
                net.Info = $"game {FightGame.DFIRVersion}, {(o.Exploit != null ? "exploiter of " + Path.GetFileName(o.Exploit) : "self-play")}, " +
                           (o.Focus >= 0 ? $"focus {Characters.Get(o.Focus).Name} {o.FocusPercent}%, " : "") +
                           (o.GrabBonus > 0 ? $"grab bonus {o.GrabBonus.ToString(CultureInfo.InvariantCulture)}, " : "") +
                           (o.ExploreThrows > 0 ? $"throw exploration {o.ExploreThrows.ToString(CultureInfo.InvariantCulture)}, " : "") +
                           $"{it} iterations, {samples:N0} samples, {DateTime.Now:yyyy-MM-dd}";
                File.WriteAllBytes(o.Out, net.Save());
            }
            void NewMatch(Env env)
            {
                var r = env.Rng;
                int c1 = r.Next(Characters.Count), c2 = r.Next(Characters.Count);
                int learnerSide = r.Next(2);
                if (o.Focus >= 0 && r.Next(100) < o.FocusPercent) { if (learnerSide == 0) c1 = o.Focus; else c2 = o.Focus; }
                env.Game = FightGame.Create(new MatchSettings(r.Next(1, int.MaxValue), c1, c2));
                if (frozen != null) env.Type = OppType.Frozen;
                else
                {
                    int roll = r.Next(100);
                    env.Type = roll < 50 ? OppType.Self : roll < 80 ? OppType.Past : roll < 90 ? OppType.Fundamentals : OppType.Cpu;
                }
                for (int i = 0; i < 2; i++)
                {
                    var side = env.Sides[i] ?? new Side();
                    side.Samples.Clear();
                    side.Scripted = null;
                    bool learner = i == learnerSide || env.Type == OppType.Self;
                    side.Learner = learner;
                    if (learner) side.Net = net;
                    else if (env.Type == OppType.Past) side.Net = pool[r.Next(pool.Count)];
                    else if (env.Type == OppType.Frozen) side.Net = frozen;
                    else
                    {
                        side.Net = null;
                        side.Scripted = env.Type == OppType.Fundamentals ? (IFighterAI)new FundamentalsAi() : new CpuAi();
                        side.Scripted.Reset(i, r.Next());
                    }
                    if (side.Net != null)
                    {
                        side.Agent = new RlAgent(side.Net.ObservationDelay, side.Net.HoldFrames);
                        side.Agent.Reset(i, r.Next());
                        side.Scratch = new RlNetwork.Scratch(side.Net);
                    }
                    side.HpMe = side.HpOpp = 0;
                    side.OppThrown = false;
                    env.Sides[i] = side;
                }
                env.Matches++;
            }
            static int ThrowCandidates(GameState s, int me, bool[] mask, bool[] pick)
            {
                Array.Clear(pick, 0, pick.Length);
                var f = s.Fighters[me]; var o = s.Fighters[1 - me];
                if (f.Airborne || !FightGame.CanGrab(s, me)) return 0;
                var cf = Characters.Get(f.CharacterId); var co = Characters.Get(o.CharacterId);
                Box a = cf.PushStand.ToWorld(f.X, f.Y, f.Facing);
                Box d = (o.Crouching ? co.PushCrouch : co.PushStand).ToWorld(o.X, o.Y, o.Facing);
                int gap = a.X0 > d.X1 ? a.X0 - d.X1 : d.X0 > a.X1 ? d.X0 - a.X1 : 0;
                int n = 0;
                for (int k = 0; k < RlActions.All.Length; k++)
                {
                    if (!mask[k]) continue;
                    int id = DfiActions.MoveIdOf(f.CharacterId, RlActions.All[k]);
                    if (id < 0) continue;
                    var m = cf.GetMove(id);
                    if (m.Type == MoveType.Throw && m.MeterCost == 0 && m.ThrowRange > 0 && gap <= m.ThrowRange) { pick[k] = true; n++; }
                }
                return n;
            }

            static int NthTrue(bool[] flags, int n)
            {
                for (int k = 0; k < flags.Length; k++) if (flags[k] && n-- == 0) return k;
                return -1;
            }

            void Rollout(Env env, int frames)
            {
                var keys = new ushort[2];
                for (int f = 0; f < frames; f++)
                {
                    var g = env.Game;
                    var s = g.State;
                    bool fighting = s.Phase == MatchPhase.Fighting;
                    for (int i = 0; i < 2; i++)
                    {
                        var side = env.Sides[i];
                        if (side.Scripted != null) { keys[i] = side.Scripted.Decide(s); continue; }
                        if (!side.Agent.Tick(s)) { keys[i] = side.Agent.Continue(); continue; }
                        side.Net.Forward(side.Agent.Observation, side.Agent.Mask, side.Scratch);
                        int action = RlAi.Sample(side.Scratch.Probs, (float)env.Rng.NextDouble());
                        bool forcedNow = false;
                        int candidates = 0;
                        if (side.Learner && exploreThrows > 0 && env.Rng.NextDouble() < exploreThrows)
                        {
                            candidates = ThrowCandidates(s, i, side.Agent.Mask, side.ThrowPick);
                            if (candidates > 0)
                            {
                                action = NthTrue(side.ThrowPick, env.Rng.Next(candidates));
                                Interlocked.Increment(ref forcedThrows); forcedNow = true;
                            }
                        }
                        else if (side.Learner && exploreThrows > 0) candidates = ThrowCandidates(s, i, side.Agent.Mask, side.ThrowPick);
                        double behaviour = side.Scratch.Probs[action];
                        if (candidates > 0)
                            behaviour = (1 - exploreThrows) * behaviour + (side.ThrowPick[action] ? exploreThrows / candidates : 0);
                        if (side.Learner)
                            side.Samples.Add(new Sample
                            {
                                Obs = (float[])side.Agent.Observation.Clone(),
                                Mask = (bool[])side.Agent.Mask.Clone(),
                                Action = action,
                                LogProb = (float)Math.Log(Math.Max(behaviour, 1e-8)),
                                Value = side.Scratch.Value,
                                Forced = forcedNow,
                            });
                        keys[i] = side.Agent.Apply(action);
                    }

                    int round = s.RoundIndex;
                    g.Step(keys[0], keys[1]);
                    s = g.State;

                    for (int i = 0; i < 2; i++)
                    {
                        var side = env.Sides[i];
                        int hpMe = s.Fighters[i].Health, hpOpp = s.Fighters[1 - i].Health;
                        var meF = s.Fighters[i];
                        bool oppThrown = s.Fighters[1 - i].Action == FighterAction.BeingThrown;
                        if (fighting && side.Learner && side.Samples.Count > 0 && side.HpMe > 0)
                        {
                            var cur = side.Samples[side.Samples.Count - 1];
                            if (!cur.Done) cur.Reward += ((side.HpOpp - hpOpp) - (side.HpMe - hpMe)) / 100f;
                            if (!cur.Done && oppThrown && !side.OppThrown && meF.Action == FighterAction.Attack &&
                                Characters.Get(meF.CharacterId).GetMove(meF.MoveId)?.Type == MoveType.Throw)
                            {
                                cur.Reward += grabBonus;
                                Interlocked.Increment(ref grabsLanded);
                            }
                        }
                        side.OppThrown = oppThrown;
                        side.HpMe = hpMe;
                        side.HpOpp = hpOpp;
                    }

                    if (fighting && s.Phase != MatchPhase.Fighting)
                    {
                        var winner = s.RoundWinners[round];
                        for (int i = 0; i < 2; i++)
                        {
                            var side = env.Sides[i];
                            float r = winner == (i == 0 ? Outcome.P1 : Outcome.P2) ? 1f : winner == Outcome.Draw || winner == Outcome.None ? 0f : -1f;
                            if (side.Learner && side.Samples.Count > 0)
                            {
                                var cur = side.Samples[side.Samples.Count - 1];
                                if (!cur.Done) { cur.Reward += r; cur.Done = true; }
                            }
                        }
                        int li = env.Sides[0].Learner ? 0 : 1;
                        var lw = winner == (li == 0 ? Outcome.P1 : Outcome.P2);
                        var ll = winner == (li == 0 ? Outcome.P2 : Outcome.P1);
                        if (lw) Interlocked.Increment(ref roundsWon[(int)env.Type]);
                        if (ll) Interlocked.Increment(ref roundsLost[(int)env.Type]);
                    }

                    if (g.IsFinished)
                    {
                        var keep = new List<Sample>[2];
                        for (int i = 0; i < 2; i++)
                        {
                            keep[i] = env.Sides[i].Learner ? env.Sides[i].Samples : null;
                            if (keep[i] != null && keep[i].Count > 0) keep[i][keep[i].Count - 1].Done = true;
                        }
                        foreach (var k in keep) if (k != null && k.Count > 0) env.Finished.Add(k);
                        for (int i = 0; i < 2; i++) env.Sides[i].Samples = new List<Sample>();
                        NewMatch(env);
                    }
                }
            }


            static void ComputeAdvantages(List<Sample> t)
            {
                float next = 0, gae = 0;
                for (int i = t.Count - 1; i >= 0; i--)
                {
                    var s = t[i];
                    if (i == t.Count - 1 && !s.Done) { next = s.Value; gae = 0; continue; }
                    float nextValue = s.Done ? 0 : next;
                    float delta = s.Reward + Gamma * nextValue - s.Value;
                    gae = delta + (s.Done ? 0 : Gamma * Lambda * gae);
                    s.Advantage = gae;
                    s.Return = gae + s.Value;
                    next = s.Value;
                }
            }
            (float entropy, float kl, float clip, float vloss) Update(List<Sample> batch, float lr, float entropyCoef)
            {
                if (batch.Count < 64) return (0, 0, 0, 0);
                float mean = batch.Average(s => s.Advantage);
                float std = (float)Math.Sqrt(batch.Average(s => (s.Advantage - mean) * (s.Advantage - mean))) + 1e-6f;
                foreach (var s in batch) s.Advantage = (s.Advantage - mean) / std;

                int P = net.ParameterCount;
                var order = Enumerable.Range(0, batch.Count).ToArray();
                var rng = new Random(batch.Count ^ adamT);
                double entSum = 0, klSum = 0, clipSum = 0, vSum = 0;
                long count = 0;
                var grads = new float[threads][];
                for (int t = 0; t < threads; t++) grads[t] = new float[P];
                var total = new float[P];

                for (int epoch = 0; epoch < Epochs; epoch++)
                {
                    for (int i = order.Length - 1; i > 0; i--) { int j = rng.Next(i + 1); (order[i], order[j]) = (order[j], order[i]); }
                    for (int start = 0; start < order.Length; start += MinibatchSize)
                    {
                        int end = Math.Min(order.Length, start + MinibatchSize);
                        int n = end - start;
                        var partial = new double[threads, 4];
                        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, t =>
                        {
                            var g = grads[t];
                            Array.Clear(g, 0, P);
                            var sc = new RlNetwork.Scratch(net);
                            var dH2 = new float[net.Hidden];
                            var dH1 = new float[net.Hidden];
                            for (int k = start + t; k < end; k += threads)
                            {
                                var s = batch[order[k]];
                                net.Forward(s.Obs, s.Mask, sc);
                                float logp = (float)Math.Log(Math.Max(sc.Probs[s.Action], 1e-8f));
                                float ratio = (float)Math.Exp(logp - s.LogProb);
                                float ent = 0;
                                for (int a = 0; a < net.Actions; a++) if (sc.Probs[a] > 0) ent -= sc.Probs[a] * (float)Math.Log(sc.Probs[a]);
                                partial[t, 0] += ent;
                                partial[t, 1] += s.LogProb - logp;
                                partial[t, 2] += Math.Abs(ratio - 1) > ClipEps ? 1 : 0;
                                partial[t, 3] += (sc.Value - s.Return) * (sc.Value - s.Return);
                                net.Backward(s.Obs, s.Mask, s.Action, s.LogProb, s.Advantage, s.Return, ClipEps, ValueCoef, entropyCoef, sc, g, dH2, dH1);
                            }
                        });
                        Array.Clear(total, 0, P);
                        for (int t = 0; t < threads; t++)
                        {
                            var g = grads[t];
                            for (int p = 0; p < P; p++) total[p] += g[p];
                            entSum += partial[t, 0]; klSum += partial[t, 1]; clipSum += partial[t, 2]; vSum += partial[t, 3];
                        }
                        count += n;
                        double norm = 0;
                        for (int p = 0; p < P; p++) { total[p] /= n; norm += total[p] * (double)total[p]; }
                        norm = Math.Sqrt(norm);
                        if (!double.IsFinite(norm)) continue;
                        float scale = norm > MaxGradNorm ? (float)(MaxGradNorm / norm) : 1f;
                        Adam(total, scale, lr);
                    }
                }
                return ((float)(entSum / count), (float)(klSum / count), (float)(clipSum / count), (float)(vSum / count));
            }

            void Adam(float[] g, float scale, float lr)
            {
                const float b1 = 0.9f, b2 = 0.999f, eps = 1e-5f;
                adamT++;
                float c1 = 1f - (float)Math.Pow(b1, adamT), c2 = 1f - (float)Math.Pow(b2, adamT);
                var p = net.Params;
                for (int i = 0; i < p.Length; i++)
                {
                    float gi = g[i] * scale;
                    adamM[i] = b1 * adamM[i] + (1 - b1) * gi;
                    adamV[i] = b2 * adamV[i] + (1 - b2) * gi * gi;
                    p[i] -= lr * (adamM[i] / c1) / ((float)Math.Sqrt(adamV[i] / c2) + eps);
                }
            }
        }
    }
}
