// Evaluation.Character.cs


using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DFIR.Core.Prediction;

namespace DFIR.RollbackLab
{
    static partial class Program
    {
        static string CharacterSection(List<string> players, Func<string, IEnumerable<string>> unitsOf, Dictionary<string, List<Match>> testSet,
                                Dictionary<string, Dictionary<int, InputProfile>> playerProfiles,
                                Dictionary<string, InputProfile> characterProfiles, Dictionary<string, InputProfile[]> groupsOf,
                                ProfileOptions opt, int train, EvalCondition main, int seed)
        {
            var configs = new List<(string name, string group, Func<string, IInputPredictor> make)>();
            InputProfile[] Groups(ProfileOptions o, string p) => o.GroupWarmup == int.MaxValue ? null : groupsOf[p];
            ProfileOptions With(Action<ProfileOptions> change) { var o = opt.Clone(); change(o); return o; }
            IInputPredictor PC(string p, bool known, ProfileOptions o) =>
                InputPredictors.Create(PredictorType.PlayerCharacter, known ? playerProfiles[p][train] : null, characterProfiles[p], o, Groups(o, p));

            configs.Add(("STANDARD", "early", p => new StandardPredictor()));
            configs.Add(("Character profile only (no in-match learning)", "early", p => InputPredictors.Create(PredictorType.Character, null, characterProfiles[p], opt, Groups(opt, p))));
            configs.Add(("In-match learning only (PLAYER, no data)", "early", p => InputPredictors.Create(PredictorType.Player, null, null, opt)));
            configs.Add(("In-match learning + character profile (NEW PLAYER)", "early", p => PC(p, false, opt)));
            configs.Add(("Known player: PLAYER", "early", p => InputPredictors.Create(PredictorType.Player, playerProfiles[p][train], null, opt)));
            configs.Add(("Known player: PLAYER+CHARACTER", "early", p => PC(p, true, opt)));

            var confidences = new[] { 30, 40, 50, 60, 70, 90 };
            var ks = new[] { 1, 2, 4, 8, 16 };
            var blends = new[] { ProfileBlend.PlayerFirst, ProfileBlend.Fallback, ProfileBlend.Joint };
            foreach (int c in confidences)
            {
                var o = With(x => x.CharacterConfidence = c);
                configs.Add(($"confidence {c}%", "new", p => PC(p, false, o)));
                configs.Add(($"confidence {c}%", "known", p => PC(p, true, o)));
            }
            foreach (int k in ks)
            {
                var o = With(x => x.BlendK = k);
                configs.Add(($"prior strength {k}", "new", p => PC(p, false, o)));
                configs.Add(($"prior strength {k}", "known", p => PC(p, true, o)));
            }
            foreach (var b in blends)
            {
                var o = With(x => x.Blend = b);
                configs.Add(($"blend {b.ToString().ToUpperInvariant()}", "new", p => PC(p, false, o)));
                configs.Add(($"blend {b.ToString().ToUpperInvariant()}", "known", p => PC(p, true, o)));
            }
            {
                var o = With(x => x.Interpolate = false);
                configs.Add(("no interpolation (0.1.20 choice)", "new", p => PC(p, false, o)));
                configs.Add(("no interpolation, in-match only", "new-ref", p => InputPredictors.Create(PredictorType.Player, null, null, o)));
            }

            var jobs = new List<(int c, string p, string unit)>();
            for (int c = 0; c < configs.Count; c++) foreach (var p in players) foreach (var u in unitsOf(p)) jobs.Add((c, p, u));
            var res = new RollbackStats[jobs.Count];
            Console.Error.WriteLine($"evaluation: character profile, {jobs.Count * testSet[jobs[0].unit].Count:N0} match replays...");
            Parallel.For(0, jobs.Count, k =>
            {
                var (c, p, u) = jobs[k];
                var t = new RollbackStats();
                foreach (var m in testSet[u])
                    t.Add(RollbackEmulator.Run(m.Settings, m.Inputs, m.Frames, m.Side, configs[c].make(u), main.Arrivals(m)));
                res[k] = t;
            });
            var stats = new Dictionary<(int c, string p), RollbackStats>();
            for (int k = 0; k < jobs.Count; k++)
            {
                if (!stats.TryGetValue((jobs[k].c, jobs[k].p), out var t)) stats[(jobs[k].c, jobs[k].p)] = t = new RollbackStats();
                t.Add(res[k]);
            }

            string F(double x, string fmt = "0.0") => double.IsNaN(x) ? "-" : x.ToString(fmt, CultureInfo.InvariantCulture);
            string S(double x) => double.IsFinite(x) ? Math.Round(x).ToString("+0;-0;0", CultureInfo.InvariantCulture) : "-";
            string P(double p) => double.IsNaN(p) ? "-" : p < 0.001 ? "<0.001" : p.ToString("0.000", CultureInfo.InvariantCulture);
            int Index(string name, string group) => configs.FindIndex(x => x.name == name && x.group == group);
            RollbackStats Total(int c, IEnumerable<string> ps) { var t = new RollbackStats(); foreach (var p in ps) t.Add(stats[(c, p)]); return t; }
            string Pct(double now, double baseline) => baseline <= 0 ? "-" : S((now / baseline - 1) * 100) + "%";

            double Pooled(int c, IEnumerable<string> ps, int w) { var t = Total(c, ps); return w < 0 ? t.RollbacksPerMinute : t.EarlyRollbacksPerMinute(w); }
            double Early(int c, string p, int w) => w < 0 ? stats[(c, p)].RollbacksPerMinute : stats[(c, p)].EarlyRollbacksPerMinute(w);

            int std = Index("STANDARD", "early");
            int inMatch = Index("In-match learning only (PLAYER, no data)", "early");
            int newPc = Index("In-match learning + character profile (NEW PLAYER)", "early");
            var windows = new[] { (0, "first 10 s"), (1, "first 30 s"), (2, "first 60 s"), (-1, "whole match") };

            var sb = new StringBuilder();
            sb.AppendLine($"## Does the character profile help? ({main.Name})");
            sb.AppendLine();
            sb.AppendLine("This section counts rollbacks (all of them, visible or not), because it compares windows of the match. " +
                          "The character profile is meant for players the game knows little about, so this looks at new players and at the " +
                          "start of the match, before in-match learning has seen much. Windows count from the start of the match " +
                          "(the first 100 frames, 1.7 s, are the round intro, where inputs do nothing).");
            sb.AppendLine();
            sb.AppendLine("**Rollbacks per minute, all players**");
            sb.AppendLine();
            sb.AppendLine("| Predictor | " + string.Join(" | ", windows.Select(w => w.Item2)) + " |");
            sb.AppendLine("|---|" + string.Concat(windows.Select(_ => "---|")));
            for (int c = 0; c < configs.Count; c++)
            {
                if (configs[c].group != "early") continue;
                sb.AppendLine($"| {configs[c].name} | " + string.Join(" | ", windows.Select(w =>
                {
                    var t = Total(c, players);
                    return F(w.Item1 < 0 ? t.RollbacksPerMinute : t.EarlyRollbacksPerMinute(w.Item1));
                })) + " |");
            }
            sb.AppendLine();

            sb.AppendLine("**What the character profile adds for a new player** (in-match learning + character profile vs in-match learning only, paired over players)");
            sb.AppendLine();
            sb.AppendLine("| Window | In-match only | + character | Change [95% CI] | Players helped | Players hurt | p (Wilcoxon) |");
            sb.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var (w, label) in windows)
            {
                double a = Pooled(inMatch, players, w), b = Pooled(newPc, players, w);
                var diffs = players.Select(p => Early(newPc, p, w) - Early(inMatch, p, w)).ToList();
                var (z, pv, r, n) = Stats.Wilcoxon(diffs);
                var ci = Stats.Bootstrap(players, ps =>
                {
                    double x = Pooled(newPc, ps, w), y = Pooled(inMatch, ps, w);
                    return y <= 0 ? double.NaN : x / y - 1;
                }, seed: seed);
                sb.AppendLine($"| {label} | {F(a)} | {F(b)} | {Pct(b, a)} [{S(ci.lo * 100)}, {S(ci.hi * 100)}] | " +
                              $"{diffs.Count(d => d < 0)} of {players.Count} | {diffs.Count(d => d > 0)} | {P(pv)} |");
            }
            sb.AppendLine();
            sb.AppendLine("(The change and its CI both pool all players' frames; the CI resamples players.)");
            sb.AppendLine();

            sb.AppendLine("**How strongly to use it.** Each row changes one setting of PLAYER+CHARACTER (defaults: confidence " +
                $"{opt.CharacterConfidence}%, prior strength {opt.BlendK}, blend {opt.Blend.ToString().ToUpperInvariant()}, interpolated choice " +
                $"{(opt.Interpolate ? "on" : "off")}). New player = no own matches; known = {train} matches. Worst = the player hurt most, " +
                "rollbacks as a multiple of STANDARD.");
            sb.AppendLine();
            sb.AppendLine("| Setting | New player: rollbacks/min | first 30 s | vs in-match only | worst ×STANDARD | Known player: rollbacks/min | worst ×STANDARD |");
            sb.AppendLine("|---|---|---|---|---|---|---|");
            var refIn = Total(inMatch, players);
            string Worst(int c) => F(players.Max(p => (stats[(std, p)].RollbacksPerMinute > 0 ? stats[(c, p)].RollbacksPerMinute / stats[(std, p)].RollbacksPerMinute : double.NaN)), "0.00");
            foreach (var name in configs.Where(x => x.group == "new").Select(x => x.name).Distinct())
            {
                int cn = Index(name, "new"), ck = Index(name, "known");
                var tn = Total(cn, players);
                double reference = name.StartsWith("no interpolation", StringComparison.Ordinal)
                    ? Total(Index("no interpolation, in-match only", "new-ref"), players).RollbacksPerMinute : refIn.RollbacksPerMinute;
                string known = ck < 0 ? "-" : F(Total(ck, players).RollbacksPerMinute);
                sb.AppendLine($"| {name} | {F(tn.RollbacksPerMinute)} | {F(tn.EarlyRollbacksPerMinute(1))} | {Pct(tn.RollbacksPerMinute, reference)} | " +
                              $"×{Worst(cn)} | {known} | {(ck < 0 ? "-" : "×" + Worst(ck))} |");
            }
            sb.AppendLine();
            sb.AppendLine("\"vs in-match only\" compares with the same predictor without the character profile (the no-interpolation row with " +
                          "its own no-interpolation reference).");
            sb.AppendLine();
            return sb.ToString();
        }
    }
}
