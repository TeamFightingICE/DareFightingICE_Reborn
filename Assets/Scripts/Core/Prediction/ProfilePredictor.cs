// ProfilePredictor.cs
// The profile-based rollback guesses (PLAYER, PLAYER+CHARACTER, CHARACTER; see InputPredictors.cs) and their settings.
//
// Each guess is a rollout from the last received frame: step the profiles one frame at a time, taking the best next
// input, until the requested frame. On top of the 0.1.18 predictor (ProfileOptions.Baseline) it has:
//   1a. in-match learning: received inputs are added to a profile of this match (Adapt, MatchWeight);
//   1b. a fallback to STANDARD while the profile guesses worse than STANDARD would (Guard);
//   3.  cost-aware choice: the guess with the lowest expected cost, where a wrong guess that shows something
//       different costs more than one that only differs in a button still being held (VisibleCost);
//   2.  character groups: switch from the whole character profile to the profile of the group of similar players
//       that has fit this player best so far in the match (GroupWarmup).
// Deterministic. Integer math, except FactoredPick's direction x button product (a double: exact below 2^53, beyond
// that it can only reorder near-ties). The long products overflow only past ~10^8 frames in one context (weeks of play).

using System;

namespace DFIR.Core.Prediction
{
    public sealed class ProfileOptions
    {
        public ProfileBlend Blend = ProfileBlend.PlayerFirst;

        public int BlendK = 2;

        public int MinCount = 3;

        public int CharacterConfidence = 70;

        public bool Adapt = true;

        public int MatchWeight = 4;
        public bool Guard = true;
        public int GuardWindow = 600;
        public int GuardMargin = 0;

        public int VisibleCost = 0;

        public int ChangeMargin = 0;

        public bool Interpolate = true;

        public int BackoffWeight = 100;

        public bool Factored = false;


        public int GroupWarmup = 300;

        public static ProfileOptions Baseline() => new ProfileOptions { Adapt = false, Guard = false, VisibleCost = 0, GroupWarmup = int.MaxValue, Interpolate = false, Factored = false };

        public ProfileOptions Clone() => (ProfileOptions)MemberwiseClone();
    }

    public sealed class ProfilePredictor : IInputPredictor
    {
        readonly InputProfile player, character;
        readonly InputProfile[] groups;
        readonly ProfileOptions options;
        readonly bool adapt;
        const int MaxRollout = 64;
        const int LearnWindow = 128;

        InputProfile match;
        InputProfile active;
        int learned;
        int lPrev, lCur, lRun;
        int lAbs;
        sbyte[] guardRing;
        int guardPos, guardSum;
        bool useStandard;
        int[] groupHits;
        int wholeHits, scored;

        int cachedFrom = int.MinValue, cachedSteps;
        int rPrev, rCur, rRun, rAbs;
        readonly ushort[] cached = new ushort[MaxRollout];

        readonly int[] cand = new int[300];
        readonly long[] score = new long[300];

        public string Name { get; }

        public int FramesLearned { get; private set; }
        public int FramesOnStandard { get; private set; }

        public int MissedChanges { get; private set; }
        public int FalseChanges { get; private set; }
        public int WrongChanges { get; private set; }
        public int ActiveGroup { get; private set; } = -1;

        public ProfilePredictor(string name, InputProfile player, InputProfile character, InputProfile[] groups, ProfileOptions options, bool adapt)
        {
            RequireScheme(player, nameof(player));
            RequireScheme(character, nameof(character));
            if (groups != null) foreach (var g in groups) RequireScheme(g, nameof(groups));
            Name = name;
            this.player = player;
            this.character = character;
            this.groups = groups != null && groups.Length > 0 ? (InputProfile[])groups.Clone() : null;
            this.options = options?.Clone() ?? new ProfileOptions();
            this.adapt = adapt;
            BeginMatch();
        }

        static void RequireScheme(InputProfile profile, string name)
        {
            if (profile != null && profile.SituationScheme != Situation.Scheme)
                throw new ArgumentException($"Profile {name} has an incompatible scheme.", nameof(profile));
        }

        public void BeginMatch()
        {
            cachedFrom = int.MinValue;
            match = adapt ? new InputProfile { Label = "this match" } : null;
            active = character;
            ActiveGroup = -1;
            learned = -1;
            lCur = -1;
            guardRing = options.Guard ? new sbyte[Math.Max(1, options.GuardWindow)] : null;
            guardPos = guardSum = 0;
            useStandard = false;
            groupHits = groups != null ? new int[groups.Length] : null;
            wholeHits = scored = 0;
            FramesLearned = FramesOnStandard = 0;
            MissedChanges = FalseChanges = WrongChanges = 0;
        }

        public ushort Predict(IRemoteHistory h, int frame)
        {
            int k = h.LastConfirmed;
            int steps = frame - k;
            if (steps <= 0) throw new ArgumentOutOfRangeException(nameof(frame), "Frame must be greater than the last confirmed frame.");
            if (k < 0) return 0;
            if (k > learned) Learn(h, k);
            if (useStandard) return (ushort)InputProfile.Symbol(h.Confirmed(k));
            if (steps > MaxRollout) steps = MaxRollout;

            if (cachedFrom != k)
            {
                cachedFrom = k;
                cachedSteps = 0;
                rPrev = lPrev; rCur = lCur; rRun = lRun; rAbs = lAbs;
            }
            while (cachedSteps < steps)
            {
                int g = k + 1 + cachedSteps;
                int situation = h.SituationBefore(g);
                int next = Best(situation, rPrev, rCur, rRun);
                rAbs = next == rCur ? rAbs : Situation.Relative(next, situation);
                cached[cachedSteps++] = (ushort)rAbs;
                InputProfile.Advance(ref rPrev, ref rCur, ref rRun, Situation.Relative(rAbs, situation));
            }
            return cached[steps - 1];
        }

        int GuessAbs(int guess, int sit) => guess == lCur ? lAbs : Situation.Relative(guess, sit);

        void Learn(IRemoteHistory h, int k)
        {
            if (k - learned > LearnWindow) { learned = k - LearnWindow; lCur = -1; }
            for (int f = learned + 1; f <= k; f++)
            {
                int sit = h.SituationBefore(f);
                int abs = InputProfile.Symbol(h.Confirmed(f));
                int sym = Situation.Relative(abs, sit);
                if (lCur < 0) { lPrev = InputProfile.NoSymbol; lCur = sym; lRun = 1; lAbs = abs; continue; }

                FramesLearned++;
                if (useStandard) FramesOnStandard++;
                if (guardRing != null)
                {
                    int guess = GuessAbs(Best(sit, lPrev, lCur, lRun), sit);
                    int d = (guess == abs ? 1 : 0) - (lAbs == abs ? 1 : 0);
                    if (guess != abs)
                    {
                        if (guess == lAbs) MissedChanges++;
                        else if (abs == lAbs) FalseChanges++;
                        else WrongChanges++;
                    }
                    guardSum += d - guardRing[guardPos];
                    guardRing[guardPos] = (sbyte)d;
                    guardPos = (guardPos + 1) % guardRing.Length;
                }
                if (groups != null)
                {
                    scored++;
                    if (character != null && GuessAbs(Best(null, null, character, sit, lPrev, lCur, lRun), sit) == abs) wholeHits++;
                    for (int i = 0; i < groups.Length; i++) if (GuessAbs(Best(null, null, groups[i], sit, lPrev, lCur, lRun), sit) == abs) groupHits[i]++;
                }
                match?.Add(sit, lPrev, lCur, lRun, sym);
                InputProfile.Advance(ref lPrev, ref lCur, ref lRun, sym);
                lAbs = abs;
            }
            learned = k;
            useStandard = guardRing != null && guardSum < -options.GuardMargin;
            if (groups != null && scored >= options.GroupWarmup)
            {
                int best = -1, bestHits = character != null ? wholeHits : -1;
                for (int i = 0; i < groups.Length; i++)
                    if (groupHits[i] > bestHits) { best = i; bestHits = groupHits[i]; }
                ActiveGroup = best;
                active = best < 0 ? character : groups[best];
            }
        }

        public int Best(int situation, int prev, int cur, int run) => Best(player, match, active, situation, prev, cur, run);

        public int Best(InputProfile pl, InputProfile pm, InputProfile ch, int situation, int prev, int cur, int run)
        {
            if (options.Interpolate) return BestInterpolated(pl, pm, ch, situation, prev, cur, run);
            bool hasPlayer = pl != null || pm != null;
            if (!hasPlayer && ch == null) return cur;
            if (!hasPlayer || ch == null || options.Blend == ProfileBlend.Joint)
            {
                for (int level = InputProfile.Levels - 1; level >= 0; level--)
                {
                    var a = pl?.Get(level, situation, prev, cur, run);
                    var b = pm?.Get(level, situation, prev, cur, run);
                    var c = ch?.Get(level, situation, prev, cur, run);
                    if ((a?.Total ?? 0) + (b?.Total ?? 0) + (c?.Total ?? 0) >= options.MinCount)
                        return hasPlayer ? Choose(a, b, c, cur) : Confident(c, Choose(null, null, c, cur), cur);
                }
                return cur;
            }

            for (int level = InputProfile.Levels - 1; level >= 0; level--)
            {
                var a = pl?.Get(level, situation, prev, cur, run);
                var b = pm?.Get(level, situation, prev, cur, run);
                if ((a?.Total ?? 0) + (b?.Total ?? 0) < options.MinCount) continue;
                return Choose(a, b, options.Blend == ProfileBlend.PlayerFirst ? ch.Get(level, situation, prev, cur, run) : null, cur);
            }
            for (int level = InputProfile.Levels - 1; level >= 0; level--)
            {
                var c = ch.Get(level, situation, prev, cur, run);
                if ((c?.Total ?? 0) >= options.MinCount) return Confident(c, Choose(null, null, c, cur), cur);
            }
            return cur;
        }

        const long One = 1L << 20, Unit = 1024;
        readonly long[] prob = new long[300];
        readonly InputProfile.Node[] la = new InputProfile.Node[InputProfile.MaxLevels],
                                     lb = new InputProfile.Node[InputProfile.MaxLevels],
                                     lc = new InputProfile.Node[InputProfile.MaxLevels];


        int BestInterpolated(InputProfile pl, InputProfile pm, InputProfile ch, int situation, int prev, int cur, int run)
        {
            bool hasPlayer = pl != null || pm != null;
            bool usePlayer = hasPlayer && (pl?.Get(0, situation, prev, cur, run)?.Total ?? 0) + (pm?.Get(0, situation, prev, cur, run)?.Total ?? 0) > 0;
            bool useCharacter = ch != null && (!usePlayer || options.Blend != ProfileBlend.Fallback);
            if (!usePlayer && !useCharacter) return cur;

            int n = 0;
            cand[n++] = cur;
            for (int level = 0; level < InputProfile.Levels; level++)
            {
                la[level] = usePlayer ? pl?.Get(level, situation, prev, cur, run) : null;
                lb[level] = usePlayer ? pm?.Get(level, situation, prev, cur, run) : null;
                lc[level] = useCharacter ? ch?.Get(level, situation, prev, cur, run) : null;
                n = AddAll(la[level], n); n = AddAll(lb[level], n); n = AddAll(lc[level], n);
            }
            for (int i = 0; i < n; i++) prob[i] = i == 0 ? One : 0;

            for (int level = 0; level < InputProfile.Levels; level++)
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
                        long p = (a?.CountOf(s) ?? 0) + (long)options.MatchWeight * (b?.CountOf(s) ?? 0);
                        if (options.Blend == ProfileBlend.Joint) e = Unit * (p + (c?.CountOf(s) ?? 0));
                        else e = Unit * p + (nc > 0 ? Unit * options.BlendK * c.CountOf(s) / nc : 0);
                    }
                    score[i] = e;
                    total += e;
                    if (e > 0) distinct++;
                }
                if (total == 0) continue;
                long d = distinct * Unit * options.BackoffWeight / 100;
                for (int i = 0; i < n; i++) prob[i] = (score[i] * One + d * prob[i]) / (total + d);

            }
            for (int i = 0; i < n; i++) score[i] = prob[i];
            int best = options.Factored ? FactoredPick(n) : Argmax(n);
            if (!usePlayer && cand[best] != cur && prob[best] * 100 < options.CharacterConfidence * One) return cur;
            return cand[best];
        }

        int Argmax(int n)
        {
            int best = 0;
            for (int i = 1; i < n; i++)
                if (score[i] > score[best] || score[i] == score[best] && best != 0 && cand[i] < cand[best]) best = i;
            return best;
        }

        readonly int[] directions = new int[16], buttons = new int[16];
        readonly long[] directionScore = new long[16], buttonScore = new long[16];

        const int ButtonMask = (int)(InputBits.Punch | InputBits.Kick | InputBits.Super | InputBits.Parry);

        int FactoredPick(int n)
        {
            const int buttonMask = ButtonMask;
            int nd = 0; int nb = 0;
            long total = 0;
            for (int i = 0; i < n; i++)
            {
                total += score[i];
                int direction = cand[i] & ~buttonMask, button = cand[i] & buttonMask;
                int di = Array.IndexOf(directions, direction, 0, nd); if (di < 0) { di = nd; directions[nd] = direction; directionScore[nd++] = 0; }
                int bi = Array.IndexOf(buttons, button, 0, nb); if (bi < 0) { bi = nb; buttons[nb] = button; buttonScore[nb++] = 0; }
                directionScore[di] += score[i];
                buttonScore[bi] += score[i];
            }
            int cur = cand[0];
            int bestSym = cur;
            double bestVal = (double)directionScore[Array.IndexOf(directions, cur & ~buttonMask, 0, nd)] * buttonScore[Array.IndexOf(buttons, cur & buttonMask, 0, nb)];
            for (int di = 0; di < nd; di++)
            {
                for (int bi = 0; bi < nb; bi++)
                {
                    int s = directions[di] | buttons[bi];
                    double val = (double)directionScore[di] * buttonScore[bi];
                    if (val > bestVal || (val == bestVal && bestSym != cur && s < bestSym)) { bestVal = val; bestSym = s; }
                }
            }
            long synthesized = total > 0 ? (long)(bestVal / total) : 0;
            for (int i = 0; i < n; i++)
                if (cand[i] == bestSym) { if (prob[i] < synthesized) prob[i] = synthesized; return i; }
            if (n >= cand.Length) return 0;
            cand[n] = bestSym; score[n] = synthesized; prob[n] = synthesized;
            return n;
        }

        int Confident(InputProfile.Node c, int best, int cur) =>
            best == cur || c == null || Support(c, best) * 100 >= (long)options.CharacterConfidence * c.Total ? best : cur;

        long Support(InputProfile.Node c, int s)
        {
            long k = c.CountOf(s);
            if (!options.Factored || c.Total == 0) return k;
            long direction = 0, button = 0;
            for (int i = 0; i < c.Count; i++)
            {
                if ((c.Symbols[i] & ~ButtonMask) == (s & ~ButtonMask)) direction += c.Counts[i];
                if ((c.Symbols[i] & ButtonMask) == (s & ButtonMask)) button += c.Counts[i];
            }
            return Math.Max(k, direction * button / c.Total);
        }

        int Choose(InputProfile.Node a, InputProfile.Node b, InputProfile.Node c, int cur)
        {
            int n = 0;
            cand[n++] = cur;
            n = AddAll(a, n);
            n = AddAll(b, n);
            n = AddAll(c, n);

            long nc = c?.Total ?? 0;
            for (int i = 0; i < n; i++)
            {
                int s = cand[i];
                long p = (a?.CountOf(s) ?? 0) + (long)options.MatchWeight * (b?.CountOf(s) ?? 0);
                score[i] = nc == 0 ? p : p * nc + (long)options.BlendK * c.CountOf(s);
            }
            if (options.Factored) return cand[FactoredPick(n)];
            int best = 0;
            long bestScore = 0, curScore = 0;
            for (int i = 0; i < n; i++)
            {
                long sc = score[i];
                if (options.VisibleCost > 0)
                {
                    int look = Look(cand[i], cur);
                    long same = 0;
                    for (int j = 0; j < n; j++) if (Look(cand[j], cur) == look) same += score[j];
                    sc += options.VisibleCost * same;
                }
                if (i == 0) { bestScore = curScore = sc; continue; }
                if (sc > bestScore || (sc == bestScore && best != 0 && cand[i] < cand[best])) { best = i; bestScore = sc; }
            }
            if (best != 0 && options.ChangeMargin > 0 && bestScore * 100 <= curScore * (100 + options.ChangeMargin)) best = 0;
            return cand[best];
        }

        int AddAll(InputProfile.Node x, int n)
        {
            if (x == null) return n;
            for (int i = 0; i < x.Count; i++)
            {
                int s = x.Symbols[i], j = 0;
                while (j < n && cand[j] != s) j++;
                if (j == n && n < cand.Length) cand[n++] = s;
            }
            return n;
        }

        static int Look(int s, int cur)
        {
            const int buttons = (int)(InputBits.Punch | InputBits.Kick | InputBits.Super | InputBits.Parry);
            return (s & ~buttons) | ((s & buttons & ~cur) << 8);
        }
    }

}