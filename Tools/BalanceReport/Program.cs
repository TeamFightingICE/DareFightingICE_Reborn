// Program.cs
// Headless balance report. Plays AI-vs-AI matches for every character matchup (both sides, all four
// characters including mirrors) on the real deterministic simulation and writes a markdown report:
//   * matchup win-rate matrix (rounds), per-character round results, KO / timeout split
//   * damage per round, hits, blocks, best combos, supers
//   * where the damage comes from (damage by move) and what each character actually uses (move usage)
//   * a static section from the move data: frame data, on-hit / on-block, reversals, reach
// Everything is seeded, so the same command gives the same report.
//
//   dotnet run -c Release --project Tools/BalanceReport -- [--matches 50] [--ai CPU] [--out docs/BALANCE_REPORT.md]
//   --matches N : matches per ordered pair (A as P1 vs B as P2); every unordered matchup gets 2N
//   --ai NAME   : AiRegistry name used for both sides (CPU, RANDOM, MCTS, MCTS200, FUNDAMENTALS, RL)
//   --policy P  : RL policy file for --ai RL (default Assets/Resources/AI/rl_policy.bytes)
// Matches run in parallel on every core; each is seeded by its index, so the report doesn't depend on the thread count.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DFIR.Core.AI;
using DFIR.Core.AI.Rl;
using DFIR.Core.Sim;

namespace DFIR.BalanceReport
{
    sealed class CharStats
    {
        public int Rounds, Wins, Losses, Draws, KoWins, TimeoutWins, KoLosses;
        public long DamageDealt, ChipDealt, DamageTaken, HpLeftOnWin;
        public int Hits, Blocked, Throws, Techs, Supers, MaxCombo, CombosOf3;
        public readonly long[] MoveUses = new long[DFIMoves.Count];
        public readonly long[] MoveHits = new long[DFIMoves.Count];
        public readonly long[] MoveDamage = new long[DFIMoves.Count];

        public void Add(CharStats o)
        {
            Rounds += o.Rounds; Wins += o.Wins; Losses += o.Losses; Draws += o.Draws; KoWins += o.KoWins;
            TimeoutWins += o.TimeoutWins; KoLosses += o.KoLosses; DamageDealt += o.DamageDealt; ChipDealt += o.ChipDealt;
            DamageTaken += o.DamageTaken; HpLeftOnWin += o.HpLeftOnWin; Hits += o.Hits; Blocked += o.Blocked;
            Throws += o.Throws; Techs += o.Techs; Supers += o.Supers; CombosOf3 += o.CombosOf3;
            if (o.MaxCombo > MaxCombo) MaxCombo = o.MaxCombo;
            for (int i = 0; i < DFIMoves.Count; i++) { MoveUses[i] += o.MoveUses[i]; MoveHits[i] += o.MoveHits[i]; MoveDamage[i] += o.MoveDamage[i]; }
        }
    }

    /// <summary>Everything one worker thread counts; merged at the end.</summary>
    sealed class Totals
    {
        public readonly CharStats[] Stats;
        public readonly int[,] RoundsWon, RoundsPlayed, MatchWins, MatchesPlayed;
        public readonly int[] SideWins = new int[3];   // rounds: P1, P2, draw
        public long Frames;

        public Totals(int n)
        {
            Stats = new CharStats[n];
            for (int c = 0; c < n; c++) Stats[c] = new CharStats();
            RoundsWon = new int[n, n]; RoundsPlayed = new int[n, n]; MatchWins = new int[n, n]; MatchesPlayed = new int[n, n];
        }

        public void Add(Totals o)
        {
            int n = Stats.Length;
            for (int c = 0; c < n; c++) Stats[c].Add(o.Stats[c]);
            for (int a = 0; a < n; a++)
                for (int b = 0; b < n; b++)
                {
                    RoundsWon[a, b] += o.RoundsWon[a, b]; RoundsPlayed[a, b] += o.RoundsPlayed[a, b];
                    MatchWins[a, b] += o.MatchWins[a, b]; MatchesPlayed[a, b] += o.MatchesPlayed[a, b];
                }
            for (int i = 0; i < 3; i++) SideWins[i] += o.SideWins[i];
            Frames += o.Frames;
        }
    }

    static class Program
    {
        const int Px = SimConstants.SubPixelsPerPixel;

        static int Main(string[] args)
        {
            int matches = 50;
            string ai = "CPU";
            string output = Path.Combine("docs", "BALANCE_REPORT.md");
            string policy = Path.Combine("Assets", "Resources", "AI", "rl_policy.bytes");
            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("missing value after " + args[i]);
                    switch (args[i])
                    {
                        case "--matches": matches = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--ai": ai = Next().ToUpperInvariant(); break;
                        case "--out": output = Next(); break;
                        case "--policy": policy = Next(); break;
                        default: Console.Error.WriteLine("unknown option " + args[i]); return 2;
                    }
                }
            }
            catch (Exception e) when (e is ArgumentException || e is FormatException || e is OverflowException)
            {
                Console.Error.WriteLine("Error: " + e.Message);
                return 2;
            }
            if (matches < 1) { Console.Error.WriteLine("Error: --matches must be at least 1"); return 2; }
            if (File.Exists(policy) && !RlPolicy.TryLoadDefault(File.ReadAllBytes(policy), out string policyError))
                Console.Error.WriteLine("RL policy not loaded: " + policyError);
            if (!AiRegistry.Contains(ai)) { Console.Error.WriteLine("unknown AI " + ai); return 2; }

            int n = Characters.Count;
            var total = new Totals(n);
            int jobs = n * n * matches, done = 0;
            var gate = new object();

            // Every match is independent (its own game and AIs, seeded by its index), so they run on all cores; the
            // result doesn't depend on the order or the number of threads.
            var sw = Stopwatch.StartNew();
            System.Threading.Tasks.Parallel.For(0, jobs, () => new Totals(n), (job, _, local) =>
            {
                int pair = job / matches, m = job % matches;
                int a = pair / n, b = pair % n;
                int seed = 1 + pair * 100000 + m;
                local.Frames += PlayMatch(seed, a, b, ai, local);
                int d = System.Threading.Interlocked.Increment(ref done);
                if (d % Math.Max(1, jobs / 20) == 0) Console.Error.WriteLine($"  {d}/{jobs} matches, {sw.Elapsed.TotalSeconds:0} s");
                return local;
            }, local => { lock (gate) total.Add(local); });
            sw.Stop();

            string report = Report(ai, matches, total.Stats, total.RoundsWon, total.RoundsPlayed, total.MatchWins, total.MatchesPlayed,
                                   total.SideWins, total.Frames, sw.Elapsed);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            File.WriteAllText(output, report);
            Console.WriteLine(report);
            Console.Error.WriteLine($"{jobs} matches, {total.Frames:N0} frames in {sw.Elapsed.TotalSeconds:0.0} s -> {output}");
            return 0;
        }

        // ------------------------------------------------------------------
        // One match

        static long PlayMatch(int seed, int c1, int c2, string aiName, Totals t)
        {
            var stats = t.Stats;
            var roundsWon = t.RoundsWon; var roundsPlayed = t.RoundsPlayed;
            var matchWins = t.MatchWins; var matchesPlayed = t.MatchesPlayed; var sideWins = t.SideWins;
            var g = FightGame.Create(new MatchSettings(seed, c1, c2));
            var ais = new[] { AiRegistry.Create(aiName), AiRegistry.Create(aiName) };
            ais[0].Reset(0, seed);
            ais[1].Reset(1, seed);
            int[] ch = { c1, c2 };

            var s = g.State;
            var prevHit = new int[2];
            var prevAction = new FighterAction[2];
            var prevMove = new int[2];
            var prevMoveFrame = new int[2];
            var prevProjActive = new bool[2];
            var prevProjMove = new int[2];
            var prevProjX = new int[2];   // where it would be this frame
            var prevPhase = s.Phase;
            int prevClash = 0;

            while (!g.IsFinished)
            {
                for (int i = 0; i < 2; i++)
                {
                    var f = s.Fighters[i];
                    prevHit[i] = f.HitSerial;
                    prevAction[i] = f.Action;
                    prevMove[i] = f.MoveId;
                    prevMoveFrame[i] = f.MoveFrame;
                    prevProjActive[i] = s.Projectiles[i].Active;
                    prevProjMove[i] = s.Projectiles[i].MoveId;
                    prevProjX[i] = s.Projectiles[i].X + s.Projectiles[i].VelX;
                }
                prevClash = s.ClashSerial;
                prevPhase = s.Phase;
                int round = s.RoundIndex;

                g.Step(ais[0].Decide(s), ais[1].Decide(s));

                bool clashed = s.ClashSerial != prevClash;
                for (int i = 0; i < 2; i++)
                {
                    var f = s.Fighters[i];
                    var st = stats[ch[i]];

                    // Move starts (MoveFrame stays 1 through hitstop: count the first frame only).
                    if (f.Action == FighterAction.Attack && f.MoveFrame == 1 &&
                        !(prevAction[i] == FighterAction.Attack && prevMove[i] == f.MoveId && prevMoveFrame[i] == 1))
                    {
                        st.MoveUses[f.MoveId]++;
                        if (f.MoveId == DFIMoves.Super) st.Supers++;
                    }

                    // Hits taken by the opponent of i.
                    var d = s.Fighters[1 - i];
                    if (d.HitSerial == prevHit[1 - i]) continue;
                    int move = -1;
                    // The projectile only if it vanished where the hit landed (not off-screen on the same frame as a melee hit).
                    if (prevProjActive[i] && !s.Projectiles[i].Active && !clashed && Math.Abs(d.LastHitX - prevProjX[i]) <= 64 * SimConstants.SubPixelsPerPixel)
                        move = prevProjMove[i];
                    else if (f.Action == FighterAction.Attack) move = f.MoveId;

                    if (d.LastHitBlocked)
                    {
                        if (d.LastHitStrength == HitStrength.Throw) { st.Techs++; continue; }
                        st.Blocked++;
                        st.ChipDealt += d.LastHitDamage;
                    }
                    else
                    {
                        st.Hits++;
                        if (d.LastHitStrength == HitStrength.Throw) st.Throws++;
                        st.DamageDealt += d.LastHitDamage;
                        stats[ch[1 - i]].DamageTaken += d.LastHitDamage;
                        if (d.ComboCount > st.MaxCombo) st.MaxCombo = d.ComboCount;
                        if (d.ComboCount == 3) st.CombosOf3++;
                    }
                    if (move >= 0 && !d.LastHitBlocked)   // like Hits / DamageDealt: chip is counted in ChipDealt
                    {
                        st.MoveHits[move]++;
                        st.MoveDamage[move] += d.LastHitDamage;
                    }
                }

                // Round ended this frame.
                if (prevPhase == MatchPhase.Fighting && s.Phase == MatchPhase.RoundOver)
                {
                    var w = s.RoundWinners[round];
                    var why = s.RoundCause[round];
                    sideWins[w == Outcome.P1 ? 0 : w == Outcome.P2 ? 1 : 2]++;
                    for (int i = 0; i < 2; i++)
                    {
                        var st = stats[ch[i]];
                        st.Rounds++;
                        roundsPlayed[ch[i], ch[1 - i]]++;
                        Outcome me = i == 0 ? Outcome.P1 : Outcome.P2;
                        if (w == Outcome.Draw) st.Draws++;
                        else if (w == me)
                        {
                            st.Wins++;
                            roundsWon[ch[i], ch[1 - i]]++;
                            st.HpLeftOnWin += s.Fighters[i].Health;
                            if (why == RoundEndCause.Timeout) st.TimeoutWins++; else st.KoWins++;
                        }
                        else
                        {
                            st.Losses++;
                            if (why != RoundEndCause.Timeout) st.KoLosses++;
                        }
                    }
                }
            }

            var mw = s.MatchWinner;
            matchesPlayed[c1, c2]++;
            if (c1 != c2) matchesPlayed[c2, c1]++;
            if (mw == Outcome.P1) matchWins[c1, c2]++;
            else if (mw == Outcome.P2) matchWins[c2, c1]++;
            return g.Frame;
        }

        // ------------------------------------------------------------------
        // Report

        static string Pct(double num, double den) => den <= 0 ? "-" : (100.0 * num / den).ToString("0", CultureInfo.InvariantCulture) + "%";
        static string F1(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);

        static string Report(string ai, int matches, CharStats[] stats, int[,] roundsWon, int[,] roundsPlayed, int[,] matchWins, int[,] matchesPlayed,
                             int[] sideWins, long frames, TimeSpan time)
        {
            int n = Characters.Count;
            string[] names = Enumerable.Range(0, n).Select(c => Characters.Get(c).Name).ToArray();
            var sb = new StringBuilder();
            sb.AppendLine("# Balance Report");
            sb.AppendLine();
            sb.AppendLine($"Game version **{FightGame.DFIRVersion}**. AI: **{ai}** on both sides. {matches} matches per ordered pair " +
                          $"({2 * matches} per matchup, both sides), {n * n * matches} matches, {frames:N0} frames simulated in {time.TotalSeconds:0} s.");
            sb.AppendLine("Generated by `dotnet run -c Release --project Tools/BalanceReport`. Seeded, so it is reproducible.");
            if (ai == "RL" && RlPolicy.Default != null) sb.AppendLine($"RL policy: {RlPolicy.Default.Info}.");
            sb.AppendLine();

            // Overall
            sb.AppendLine("## Round results by character");
            sb.AppendLine();
            sb.AppendLine("| Character | Round win rate | Wins (KO / time) | Losses (by KO) | Draws | Avg damage dealt / round | Avg damage taken / round | Avg HP left when winning |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|");
            for (int c = 0; c < n; c++)
            {
                var s = stats[c];
                sb.AppendLine($"| {names[c]} | **{Pct(s.Wins, s.Rounds - s.Draws)}** | {s.Wins} ({s.KoWins} / {s.TimeoutWins}) | {s.Losses} ({s.KoLosses}) | {s.Draws} | " +
                              $"{F1((double)s.DamageDealt / Math.Max(1, s.Rounds))} | {F1((double)s.DamageTaken / Math.Max(1, s.Rounds))} | {F1((double)s.HpLeftOnWin / Math.Max(1, s.Wins))} |");
            }
            sb.AppendLine();
            sb.AppendLine("Win rate excludes draws. Mirror matches count for both sides, so they pull every character toward 50%.");
            int decided = sideWins[0] + sideWins[1];
            sb.AppendLine($"Side check: P1 won {Pct(sideWins[0], decided)} of decided rounds ({sideWins[2]} draws). It should be near 50%.");
            sb.AppendLine();

            // Matchups
            sb.AppendLine("## Matchup chart (round win rate of the row character against the column character)");
            sb.AppendLine();
            sb.Append("| vs |");
            foreach (var nm in names) sb.Append(' ').Append(nm).Append(" |");
            sb.AppendLine(" Overall (no mirrors) |");
            sb.Append("|---|");
            for (int c = 0; c <= n; c++) sb.Append("---|");
            sb.AppendLine();
            for (int a = 0; a < n; a++)
            {
                sb.Append("| **").Append(names[a]).Append("** |");
                int won = 0, played = 0;
                for (int b = 0; b < n; b++)
                {
                    if (a == b) { sb.Append(" (mirror) |"); continue; }
                    int ra = roundsWon[a, b], rb = roundsWon[b, a];
                    sb.Append(' ').Append(Pct(ra, ra + rb)).Append(" |");
                    won += ra; played += ra + rb;
                }
                sb.Append(" **").Append(Pct(won, played)).AppendLine("** |");
            }
            sb.AppendLine();
            sb.AppendLine("Match wins (best of the 3 rounds) for the same pairs:");
            sb.AppendLine();
            sb.Append("| vs |");
            foreach (var nm in names) sb.Append(' ').Append(nm).Append(" |");
            sb.AppendLine();
            sb.Append("|---|");
            for (int c = 0; c < n; c++) sb.Append("---|");
            sb.AppendLine();
            for (int a = 0; a < n; a++)
            {
                sb.Append("| **").Append(names[a]).Append("** |");
                for (int b = 0; b < n; b++)
                {
                    if (a == b) { sb.Append(" - |"); continue; }
                    sb.Append(' ').Append(matchWins[a, b]).Append('-').Append(matchWins[b, a]).Append(" |");
                }
                sb.AppendLine();
            }
            sb.AppendLine();

            // Offence
            sb.AppendLine("## Offence");
            sb.AppendLine();
            sb.AppendLine("| Character | Hits landed / round | Blocked / round | Hit rate of contacts | Throws landed | Throws teched | Supers used / round | 3-hit combos | Longest combo |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|");
            for (int c = 0; c < n; c++)
            {
                var s = stats[c];
                double r = Math.Max(1, s.Rounds);
                sb.AppendLine($"| {names[c]} | {F1(s.Hits / r)} | {F1(s.Blocked / r)} | {Pct(s.Hits, s.Hits + s.Blocked)} | {s.Throws} | {s.Techs} | " +
                              $"{(s.Supers / r).ToString("0.00", CultureInfo.InvariantCulture)} | {s.CombosOf3} | {s.MaxCombo} |");
            }
            sb.AppendLine();

            // Damage sources and usage
            sb.AppendLine("## Where the damage comes from");
            sb.AppendLine();
            sb.AppendLine("Top damage sources per character (share of all damage it dealt), and how often the AI used each move.");
            sb.AppendLine();
            for (int c = 0; c < n; c++)
            {
                var s = stats[c];
                var def = Characters.Get(c);
                sb.AppendLine($"### {names[c]}");
                sb.AppendLine();
                sb.AppendLine("| Move | Input | Uses | Hits | Damage | Share of damage | Damage per use |");
                sb.AppendLine("|---|---|---|---|---|---|---|");
                long total = Math.Max(1, s.MoveDamage.Sum());
                foreach (int id in Enumerable.Range(0, DFIMoves.Count).OrderByDescending(id => s.MoveDamage[id]).ThenByDescending(id => s.MoveUses[id]))
                {
                    if (s.MoveUses[id] == 0 && s.MoveDamage[id] == 0) continue;
                    sb.AppendLine($"| {def.GetMove(id).Name} | {MoveDemo.InputText(def, id)} | {s.MoveUses[id]} | {s.MoveHits[id]} | {s.MoveDamage[id]} | " +
                                  $"{Pct(s.MoveDamage[id], total)} | {(s.MoveUses[id] > 0 ? F1((double)s.MoveDamage[id] / s.MoveUses[id]) : "-")} |");
                }
                var unused = Enumerable.Range(0, DFIMoves.Count).Where(id => s.MoveUses[id] == 0).Select(id => def.GetMove(id).Name).ToList();
                if (unused.Count > 0) sb.AppendLine().AppendLine("Never used by the AI: " + string.Join(", ", unused) + ".");
                sb.AppendLine();
            }

            sb.Append(StaticSection());
            return sb.ToString();
        }

        // ------------------------------------------------------------------
        // Static data (independent of the AI)

        static int OnBlock(MoveDef m) => m.Blockstun - (m.Active - 1 + m.Recovery);
        static int OnHit(MoveDef m) => m.Hitstun - (m.Active - 1 + m.Recovery);
        static int StartupSf(MoveDef m) => m.Projectile != null ? m.SpawnFrame : m.Startup + 1;
        static int Damage(MoveDef m) => m.Projectile != null ? m.Projectile.Damage : m.Damage;

        static readonly int[] GroundNormals =
        {
            DFIMoves.StandA, DFIMoves.StandB, DFIMoves.StandFA, DFIMoves.StandFB,
            DFIMoves.CrouchA, DFIMoves.CrouchB, DFIMoves.CrouchFA, DFIMoves.CrouchFB,
        };

        static string StaticSection()
        {
            var sb = new StringBuilder();
            int n = Characters.Count;
            sb.AppendLine("## Character data (from the move tables, independent of the AI)");
            sb.AppendLine();
            sb.AppendLine("| Character | Walk fwd / back (px/f) | Fastest normal | Best on-block normal | Longest ground normal reach | Invincible reversals | Projectiles | Super (cost, damage) | Throw damage (P / K) |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|");
            for (int c = 0; c < n; c++)
            {
                var d = Characters.Get(c);
                var normals = GroundNormals.Select(d.GetMove).ToList();
                var fastest = normals.OrderBy(StartupSf).First();
                var plus = normals.Where(m => !m.Hitbox.IsEmpty).OrderByDescending(OnBlock).First();
                var longest = normals.Where(m => !m.Hitbox.IsEmpty).OrderByDescending(m => m.Hitbox.X1).First();
                var reversals = d.Moves.Where(m => m.InvulnerableStart == 1 && m.Stance != Stance.Air).Select(m => $"{m.Name} ({StartupSf(m)}f)").ToList();
                int projectiles = d.Moves.Count(m => m.Projectile != null);
                var sup = d.GetMove(DFIMoves.Super);
                sb.AppendLine($"| {d.Name} | {F1(d.WalkForwardSpeed / (double)Px)} / {F1(d.WalkBackSpeed / (double)Px)} | {fastest.Name} {StartupSf(fastest)}f | " +
                              $"{plus.Name} {Sign(OnBlock(plus))} | {longest.Name} {longest.Hitbox.X1 / Px} px | {(reversals.Count > 0 ? string.Join(", ", reversals) : "none")} | " +
                              $"{projectiles} | {sup.MeterCost}, {Damage(sup)}{(sup.Type == MoveType.Throw ? " (grab)" : "")} | {d.GetMove(DFIMoves.ThrowA).Damage} / {d.GetMove(DFIMoves.ThrowB).Damage} |");
            }
            sb.AppendLine();

            sb.AppendLine("### Ground normals and specials");
            sb.AppendLine();
            sb.AppendLine("Startup counts like Street Fighter (the first active frame included; fireballs: the frame the projectile appears). " +
                          "On hit / on block are for a hit on the first active frame; KD = knockdown.");
            sb.AppendLine();
            int[] listed = GroundNormals.Concat(new[] { DFIMoves.ThrowA, DFIMoves.ThrowB, DFIMoves.DpA, DFIMoves.DpB, DFIMoves.QcfA, DFIMoves.QcfB,
                                                         DFIMoves.QcbA, DFIMoves.QcbB, DFIMoves.Super }).ToArray();
            for (int c = 0; c < n; c++)
            {
                var d = Characters.Get(c);
                sb.AppendLine($"**{d.Name}**");
                sb.AppendLine();
                sb.AppendLine("| Move | Startup | Active | Recovery | Damage | Guard | On hit | On block | Notes |");
                sb.AppendLine("|---|---|---|---|---|---|---|---|---|");
                foreach (int id in listed)
                {
                    var m = d.GetMove(id);
                    bool strike = !m.Hitbox.IsEmpty && m.Type != MoveType.Throw;
                    string onHit = !strike ? "-" : m.Knockdown ? "KD" : Sign(OnHit(m));
                    string onBlock = !strike ? "-" : Sign(OnBlock(m));
                    var notes = new List<string>();
                    if (m.InvulnerableStart > 0) notes.Add($"invincible {m.InvulnerableStart}-{m.InvulnerableEnd}");
                    if (m.Projectile != null) notes.Add($"projectile {m.Projectile.SpeedX / Px} px/f, {m.Projectile.MaxLifetime}f");
                    if (m.CommandGrab) notes.Add($"command grab {m.ThrowRange / Px} px");
                    if (m.MeterCost > 0) notes.Add($"{m.MeterCost} meter");
                    if (m.CancelLevel >= 0) notes.Add(m.CancelLevel >= 3 ? "cancel: special" : "cancel: super");
                    if (strike) notes.Add($"reach {m.Hitbox.X1 / Px} px");
                    var guard = m.Projectile != null ? m.Projectile.Guard : m.Guard;
                    sb.AppendLine($"| {m.Name} | {StartupSf(m)} | {(m.Projectile != null ? "-" : m.Active.ToString())} | {m.Recovery} | {Damage(m)} | {guard} | {onHit} | {onBlock} | {string.Join(", ", notes)} |");
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }

        static string Sign(int v) => v > 0 ? "+" + v : v.ToString(CultureInfo.InvariantCulture);
    }
}
