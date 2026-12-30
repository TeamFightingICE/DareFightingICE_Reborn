// RollbackPredictionTests.cs
// The offline rollback emulator and the swappable input predictors (Core/Prediction) plus the test players
// (PersonaAi): the emulator reproduces GGPO's behaviour (one rollback per input change at a constant lag, none
// with a perfect guess or no lag, always the same final state as a straight replay), a player profile learns a
// predictable player and does not hurt an unpredictable one, profiles survive a file round trip, and the
// personas are reproducible.

using System.Collections.Generic;
using DFIR.Core;
using DFIR.Core.AI;
using DFIR.Core.Prediction;
using DFIR.Core.Sim;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class RollbackPredictionTests
    {
        sealed class Recorded
        {
            public MatchSettings Settings;
            public ushort[][] Inputs;
            public byte[][] Situations;   // per player
            public int Frames;
        }

        static Recorded Record(IFighterAI p1, IFighterAI p2, int seed)
        {
            var settings = new MatchSettings { Seed = seed, P1Character = Characters.Zen, P2Character = Characters.Zen };
            var g = FightGame.Create(settings);
            p1.Reset(0, seed);
            p2.Reset(1, seed);
            var a = new List<ushort>(); var b = new List<ushort>();
            var sa = new List<byte>(); var sb = new List<byte>();
            while (!g.IsFinished)
            {
                Assert.Less(a.Count, 30000, "match did not finish");
                sa.Add((byte)Situation.Of(g.State, 0));
                sb.Add((byte)Situation.Of(g.State, 1));
                ushort x = (ushort)InputProfile.Symbol(p1.Decide(g.State));
                ushort y = (ushort)InputProfile.Symbol(p2.Decide(g.State));
                a.Add(x); b.Add(y);
                g.Step(x, y);
            }
            return new Recorded
            {
                Settings = settings,
                Inputs = new[] { a.ToArray(), b.ToArray() },
                Situations = new[] { sa.ToArray(), sb.ToArray() },
                Frames = a.Count,
            };
        }

        static RollbackStats Emulate(Recorded m, int remote, IInputPredictor p, int lag, int jitter = 0) =>
            RollbackEmulator.Run(m.Settings, m.Inputs, m.Frames, remote, p, RollbackEmulator.Arrivals(m.Frames, lag, jitter, 7));

        static int Changes(ushort[] inputs, int frames)
        {
            int n = 0, prev = 0;   // before frame 0 GGPO predicts "nothing pressed"
            for (int f = 0; f < frames; f++) { if (inputs[f] != prev) n++; prev = inputs[f]; }
            return n;
        }

        static InputProfile ProfileOf(params (Recorded m, int side)[] matches)
        {
            var p = new InputProfile();
            foreach (var (m, side) in matches) p.AddStream(m.Inputs[side], m.Situations[side], m.Frames);
            return p;
        }

        sealed class Oracle : IInputPredictor
        {
            readonly ushort[] truth;
            public Oracle(ushort[] truth) { this.truth = truth; }
            public string Name => "ORACLE";
            public void BeginMatch() { }
            public ushort Predict(IRemoteHistory h, int frame) => truth[frame];
        }

        [Test]
        public void Standard_AtAConstantLag_RollsBackOncePerInputChange_ByExactlyTheLag()
        {
            var m = Record(PersonaAi.Create("RUSHDOWN"), new CpuAi(), 11);
            foreach (int lag in new[] { 1, 3, 6 })
            {
                var s = Emulate(m, 0, new StandardPredictor(), lag);
                Assert.AreEqual(0, s.Desyncs, "the emulated peer must end in the same state as a straight replay");
                Assert.AreEqual(Changes(m.Inputs[0], m.Frames), s.Rollbacks, $"lag {lag}: GGPO rolls back once per input change");
                Assert.AreEqual(s.WrongGuesses, s.Rollbacks, "at a constant lag one input arrives per frame");
                Assert.AreEqual(lag, s.MaxRollback);
                Assert.Greater(s.Rollbacks, 100);
            }
        }

        [Test]
        public void PerfectGuesses_OrNoLag_NeverRollBack()
        {
            var m = Record(new CpuAi(), PersonaAi.Create("MASHER"), 12);
            var oracle = Emulate(m, 1, new Oracle(m.Inputs[1]), 5, 2);
            Assert.AreEqual(0, oracle.Rollbacks);
            Assert.Greater(oracle.GuessedFrames, m.Frames / 2);
            Assert.AreEqual(0, oracle.Desyncs);

            var lag0 = Emulate(m, 1, new StandardPredictor(), 0);
            Assert.AreEqual(0, lag0.Rollbacks);
            Assert.AreEqual(0, lag0.GuessedFrames);
        }

        [Test]
        public void Jitter_MergesRollbacks_AndStillEndsInTheRightState()
        {
            var m = Record(PersonaAi.Create("ZONER"), PersonaAi.Create("SHIMMY"), 13);
            var steady = Emulate(m, 0, new StandardPredictor(), 3);
            var jittery = Emulate(m, 0, new StandardPredictor(), 3, 3);
            Assert.AreEqual(0, jittery.Desyncs);
            Assert.Less(jittery.Rollbacks, steady.Rollbacks, "several inputs arriving at once share one rollback");
            Assert.Greater(jittery.MeanRollback, steady.MeanRollback);
        }

        [Test]
        public void PlayerProfile_LearnsAPredictablePlayer()
        {
            var train1 = Record(new MetronomeAi(), new CpuAi(), 21);
            var train2 = Record(new CpuAi(), new MetronomeAi(), 22);
            var test = Record(new MetronomeAi(), PersonaAi.Create("TURTLE"), 23);
            var profile = ProfileOf((train1, 0), (train2, 1));

            var standard = Emulate(test, 0, InputPredictors.Create(PredictorType.Standard, profile, null), 3);
            var player = Emulate(test, 0, InputPredictors.Create(PredictorType.Player, profile, null), 3);
            Assert.AreEqual(0, player.Desyncs);
            Assert.Less(player.Rollbacks, standard.Rollbacks / 4, "a 96-frame loop is almost perfectly predictable");
        }

        [Test]
        public void PlayerProfile_DoesNotHurtAMemorylessPlayer()
        {
            var train = Record(new NoiseAi(), new CpuAi(), 31);
            var test = Record(new NoiseAi(), new CpuAi(), 32);
            var profile = ProfileOf((train, 0));
            var standard = Emulate(test, 0, new StandardPredictor(), 3);
            var player = Emulate(test, 0, InputPredictors.Create(PredictorType.Player, profile, null), 3);
            Assert.That(player.Rollbacks, Is.InRange(standard.Rollbacks * 95 / 100, standard.Rollbacks * 105 / 100),
                        "repeating the last input is already the best guess for NOISE");
        }

        [Test]
        public void ProfileModes_WithoutData_AndWithoutInMatchLearning_BehaveLikeStandard()
        {
            var m = Record(PersonaAi.Create("RUSHDOWN"), new CpuAi(), 41);
            int standard = Emulate(m, 0, new StandardPredictor(), 2).Rollbacks;
            var noLearning = new ProfileOptions { Adapt = false };
            foreach (var Type in new[] { PredictorType.Player, PredictorType.PlayerCharacter, PredictorType.Character })
                Assert.AreEqual(standard, Emulate(m, 0, InputPredictors.Create(Type, null, null, noLearning), 2).Rollbacks, Type.ToString());
            Assert.AreEqual(standard, Emulate(m, 0, InputPredictors.Create(PredictorType.Character, null, null), 2).Rollbacks,
                            "CHARACTER never learns during the match");
        }

        [Test]
        public void InMatchLearning_LearnsAPlayerWithoutAnyProfile()
        {
            var m = Record(new MetronomeAi(), PersonaAi.Create("TURTLE"), 42);
            var standard = Emulate(m, 0, new StandardPredictor(), 3);
            var learned = Emulate(m, 0, InputPredictors.Create(PredictorType.Player, null, null), 3);
            Assert.AreEqual(0, learned.Desyncs);
            Assert.Less(learned.Rollbacks, standard.Rollbacks / 2, "a 96-frame loop is learned within the match");
        }

        [Test]
        public void Fallback_KeepsAWrongProfile_CloseToStandard()
        {
            // Seed 48: a ZONER match whose profile is clearly wrong for TURTLE (raw 112-116% of STANDARD on test seeds 44-49 since 0.1.89).
            var zoner = ProfileOf((Record(PersonaAi.Create("ZONER"), new CpuAi(), 48), 0));
            var test = Record(PersonaAi.Create("TURTLE"), new CpuAi(), 44);
            int standard = Emulate(test, 0, new StandardPredictor(), 3).Rollbacks;
            int raw = Emulate(test, 0, InputPredictors.Create(PredictorType.Player, zoner, null, ProfileOptions.Baseline()), 3).Rollbacks;
            var guardOnly = ProfileOptions.Baseline();
            guardOnly.Guard = true;
            var guarded = InputPredictors.Create(PredictorType.Player, zoner, null, guardOnly);
            int safe = Emulate(test, 0, guarded, 3).Rollbacks;
            Assert.Greater(raw, standard * 11 / 10, "the test needs a profile that really is wrong");
            Assert.LessOrEqual(safe, standard * 105 / 100, "the fallback should bring a wrong profile back to about STANDARD");
            Assert.Less(safe, raw);
            Assert.Greater(((ProfilePredictor)guarded).FramesOnStandard, 0);
        }

        static InputProfile HoldReleaseOrLetGo(out int cur)
        {
            // After holding down-forward + punch for 5 frames: keep holding 3 times, release punch 3 times,
            // let go of everything 4 times.
            const int df = (int)(InputBits.Down | InputBits.Right);
            cur = df | (int)InputBits.Punch;
            var p = new InputProfile();
            for (int i = 0; i < 3; i++) p.Add(0, InputProfile.NoSymbol, cur, 5, cur);
            for (int i = 0; i < 3; i++) p.Add(0, InputProfile.NoSymbol, cur, 5, df);
            for (int i = 0; i < 4; i++) p.Add(0, InputProfile.NoSymbol, cur, 5, 0);
            return p;
        }

        [Test]
        public void CostAwareChoice_TreatsHoldingAndReleasingAButtonAsOnePicture()
        {
            var p = HoldReleaseOrLetGo(out int cur);
            ProfilePredictor With(ProfileOptions o) { o.Interpolate = false; return new ProfilePredictor("t", p, null, null, o, false); }
            Assert.AreEqual(0, With(new ProfileOptions { VisibleCost = 0 }).Best(0, InputProfile.NoSymbol, cur, 5),
                            "most likely single input: let go (4 of 10)");
            Assert.AreEqual(cur, With(new ProfileOptions { VisibleCost = 2 }).Best(0, InputProfile.NoSymbol, cur, 5),
                            "6 of 10 keep the down-forward picture (hold or release punch), so that is the cheaper guess; ties keep the current input");
            Assert.AreEqual(cur, With(new ProfileOptions { ChangeMargin = 50 }).Best(0, InputProfile.NoSymbol, cur, 5),
                            "4 vs 3 is not 50% more likely than holding");
        }

        /// <summary>M-PRED-3: a negative run must not sign-extend over the other key fields (all such keys collided).</summary>
        [Test]
        public void NegativeRunDoesNotCollapseProfileKeys()
        {
            var p = new InputProfile();
            p.Add(1, InputProfile.NoSymbol, 3, -1, 7);
            Assert.IsNull(p.Get(4, 2, InputProfile.NoSymbol, 5, -1), "another situation and input is another context");
            Assert.AreEqual(1, p.Get(4, 1, InputProfile.NoSymbol, 3, -1).CountOf(7));
            Assert.AreEqual(0, InputProfile.RunBucket(-5));
        }

        /// <summary>M-PRED-4: MARKOV learns the received frames before its first guess, and breaks ties by symbol.</summary>
        [Test]
        public void Markov_LearnsTheWholeWindow_AndBreaksTiesBySymbol()
        {
            const ushort a = (ushort)InputBits.Punch, b = (ushort)InputBits.Kick;
            var alternating = new ushort[100];
            for (int f = 0; f < alternating.Length; f++) alternating[f] = f % 2 == 0 ? a : b;
            var h = new FakeHistory { Inputs = alternating, LastConfirmed = 99 };   // frame 99 = b
            Assert.AreEqual(a, new MarkovPredictor(MarkovContext.Order1, null).Predict(h, 100), "after b comes a (learned from frames 0..99)");

            // From idle the player went to the higher symbol first, then the lower one: a tie, so the lower one wins.
            ushort lo = System.Math.Min(a, b), hi = System.Math.Max(a, b);
            var tie = new MarkovPredictor(MarkovContext.Order1, new[] { new ushort[] { 0, hi, 0, lo } }, adapt: false);
            Assert.AreEqual(lo, tie.Predict(new FakeHistory { Inputs = new ushort[] { 0 }, LastConfirmed = 0 }, 1));
        }

        /// <summary>M-PRED-1: PLAYER+CHARACTER without interpolation backs off to level 0 like PLAYER does.</summary>
        [Test]
        public void PlayerFirstBackoff_ReachesLevelZero()
        {
            const int fwd = (int)InputBits.Right, back = (int)InputBits.Left;
            var p = new InputProfile();
            for (int run = 1; run <= 3; run++) p.Add(0, InputProfile.NoSymbol, fwd, run, back);   // 3 at level 0, 1 per run length
            var options = new ProfileOptions { Interpolate = false };
            var playerOnly = new ProfilePredictor("t", p, null, null, options, false);
            var playerFirst = new ProfilePredictor("t", p, new InputProfile(), null, options, false);
            Assert.AreEqual(back, playerOnly.Best(0, InputProfile.NoSymbol, fwd, 20));
            Assert.AreEqual(back, playerFirst.Best(0, InputProfile.NoSymbol, fwd, 20), "same answer with an (empty) character profile");

            options.Interpolate = true;   // M-PRED-1: the predictor took a copy
            Assert.AreEqual(back, playerFirst.Best(0, InputProfile.NoSymbol, fwd, 20));
        }

        /// <summary>M-PRED-2: scheme 4 sees a parry's and a landing's real recovery; scheme 2 keeps its old codes.</summary>
        [Test]
        public void Scheme4_ParryAndLandingRecovery()
        {
            int scheme = Situation.Scheme;
            try
            {
                var parry = new Fighter
                {
                    Action = FighterAction.Parry,
                    MoveId = -1,
                    ActionFrame = SimConstants.ParryWindowFrames + SimConstants.ParryWhiffRecovery - 1
                };
                var landing = new Fighter { Action = FighterAction.Landing, LandingRecovery = 4, ActionFrame = 3 };
                Situation.Scheme = 4;
                Assert.AreEqual(0, Situation.Ready(parry), "last parry recovery frame");
                parry.ActionFrame = 0;
                Assert.AreEqual(2, Situation.Ready(parry), "parry just started");
                Assert.AreEqual(1, Situation.ActionClass(FighterAction.Landing), "landing recovery is busy");
                Assert.AreEqual(0, Situation.Ready(landing));
                Situation.Scheme = 2;
                Assert.AreEqual(2, Situation.Ready(parry), "scheme 2 unchanged");
                Assert.AreEqual(0, Situation.ActionClass(FighterAction.Landing), "scheme 2 unchanged");
            }
            finally
            {
                Situation.Scheme = scheme;
            }
        }

        [Test]
        public void InterpolatedChoice_DoesNotFollowAThinSpecificContext_AgainstPlentyOfGeneralData()
        {
            // In situation 5 the player released forward 3 times (and kept it twice) after 4 frames; everywhere else
            // they kept holding it 200 times.
            const int fwd = (int)InputBits.Right;
            var p = new InputProfile();
            for (int i = 0; i < 3; i++) p.Add(5, InputProfile.NoSymbol, fwd, 4, 0);
            for (int i = 0; i < 2; i++) p.Add(5, InputProfile.NoSymbol, fwd, 4, fwd);
            for (int i = 0; i < 200; i++) p.Add(i % 4, InputProfile.NoSymbol, fwd, 4, fwd);
            var backoff = new ProfilePredictor("t", p, null, null, new ProfileOptions { Interpolate = false }, false);
            var interpolated = new ProfilePredictor("t", p, null, null, new ProfileOptions { Interpolate = true }, false);
            Assert.AreEqual(0, backoff.Best(5, InputProfile.NoSymbol, fwd, 4), "backoff: the specific level has enough observations and decides (3 of 5)");
            Assert.AreEqual(fwd, interpolated.Best(5, InputProfile.NoSymbol, fwd, 4), "interpolated: the general levels' 200 holds tip it");
            Assert.AreEqual(fwd, interpolated.Best(0, InputProfile.NoSymbol, fwd, 4), "and elsewhere it holds, like backoff");
        }

        [Test]
        public void Profiles_KeepTheirOwnSituationScheme()
        {
            int scheme = Situation.Scheme;
            try
            {
                Situation.Scheme = 2;
                var two = new InputProfile();
                Situation.Scheme = 3;
                two.Add(0, InputProfile.NoSymbol, 0, 1, 1);
                Assert.AreEqual(5, two.NodeCount, "a scheme-2 profile keeps 5 levels after the global scheme changed");
                Assert.Throws<System.ArgumentException>(() => new ProfilePredictor("t", two, null, null, null, false), "scheme mismatch");
                Assert.Throws<System.ArgumentException>(() => new InputProfile().AddStream(new ushort[4], new byte[4], 4), "byte codes lose scheme-3 bits");
                Situation.Scheme = 2;
                Assert.DoesNotThrow(() => new ProfilePredictor("t", two, null, null, null, false));
            }
            finally
            {
                Situation.Scheme = scheme;
            }
        }

        [Test]
        public void FactoredChoice_CanPredictACombinationNeverSeenTogether()
        {
            // After neutral, held 5 frames: down 3x, down+kick 2x, forward+kick 4x.
            // Joint: forward+kick (4). Factored: down (5) x kick (6) = 30 beats forward (4) x kick (6) = 24.
            const int d = (int)InputBits.Down, k = (int)InputBits.Kick, f = (int)InputBits.Right;
            var p = new InputProfile();
            for (int i = 0; i < 3; i++) p.Add(0, InputProfile.NoSymbol, 0, 5, d);
            for (int i = 0; i < 2; i++) p.Add(0, InputProfile.NoSymbol, 0, 5, d | k);
            for (int i = 0; i < 4; i++) p.Add(0, InputProfile.NoSymbol, 0, 5, f | k);
            var joint = new ProfilePredictor("t", p, null, null, new ProfileOptions { Interpolate = false }, false);
            var factored = new ProfilePredictor("t", p, null, null, new ProfileOptions { Interpolate = false, Factored = true }, false);
            Assert.AreEqual(f | k, joint.Best(0, InputProfile.NoSymbol, 0, 5));
            Assert.AreEqual(d | k, factored.Best(0, InputProfile.NoSymbol, 0, 5));

            // An unseen pair: down 3x and forward+kick 4x -> factored can pick down+kick (never observed) only if it
            // scores best: down (3) x kick (4) = 12 vs forward (4) x kick (4) = 16 -> forward+kick; vs down (3) x none (3) = 9.
            var q = new InputProfile();
            for (int i = 0; i < 5; i++) q.Add(0, InputProfile.NoSymbol, 0, 5, d);
            for (int i = 0; i < 4; i++) q.Add(0, InputProfile.NoSymbol, 0, 5, f | k);
            for (int i = 0; i < 2; i++) q.Add(0, InputProfile.NoSymbol, 0, 5, k);
            // directions: down 5, forward 4, none 2; buttons: none 5, kick 6 -> down+kick = 30, never seen together.
            var unseen = new ProfilePredictor("t", q, null, null, new ProfileOptions { Interpolate = false, Factored = true }, false);
            Assert.AreEqual(d | k, unseen.Best(0, InputProfile.NoSymbol, 0, 5));

            // The same data as a CHARACTER profile: the confidence check must see down+kick's factored support
            // (11 * 5/11 * 6/11 = 2.7 of 11, ~25%), not its raw count of 0.
            foreach (bool interpolate in new[] { false, true })
            {
                ProfilePredictor Char(int confidence) => new ProfilePredictor("t", null, q, null,
                    new ProfileOptions { Interpolate = interpolate, Factored = true, CharacterConfidence = confidence }, false);
                Assert.AreEqual(d | k, Char(15).Best(0, InputProfile.NoSymbol, 0, 5), "confident enough, interpolate=" + interpolate);
                Assert.AreEqual(0, Char(60).Best(0, InputProfile.NoSymbol, 0, 5), "not confident: keep the current input, interpolate=" + interpolate);
            }

            // H-4: seen together once, down+kick must keep its factored support (12 * 6/12 * 7/12 = 3.5 of 12, ~29%),
            // not drop to its raw count (1 of 12, 8%): seeing a combination more must not make it less confident.
            q.Add(0, InputProfile.NoSymbol, 0, 5, d | k);
            foreach (bool interpolate in new[] { false, true })
            {
                var once = new ProfilePredictor("t", null, q, null,
                    new ProfileOptions { Interpolate = interpolate, Factored = true, CharacterConfidence = 15 }, false);
                Assert.AreEqual(d | k, once.Best(0, InputProfile.NoSymbol, 0, 5), "seen once, interpolate=" + interpolate);
            }
        }

        [Test]
        public void CharacterGroups_SwitchToTheGroupThatFitsThePlayer()
        {
            // Group A switches between forward and punch every 6 frames, group B every 12 frames. B has more data, so
            // the whole profile (A + B) keeps holding after 6 frames, where an A player switches.
            const int fwd = (int)InputBits.Right, punch = (int)InputBits.Punch;
            InputProfile Of(ushort[] stream) { var p = new InputProfile(); p.AddStream(stream, new byte[stream.Length], stream.Length); return p; }
            var a = Of(Alternate(fwd, punch, 6, 1200));
            var b = Of(Alternate(fwd, punch, 12, 3600));
            var whole = new InputProfile();
            whole.Merge(a);
            whole.Merge(b);

            var h = new FakeHistory { Inputs = Alternate(fwd, punch, 6, 900) };
            var pred = (ProfilePredictor)InputPredictors.Create(PredictorType.Character, null, whole, null, new[] { b, a });
            int earlyWrong = 0, lateWrong = 0;
            for (int k = 0; k + 1 < h.Inputs.Length; k++)
            {
                h.LastConfirmed = k;
                bool wrong = pred.Predict(h, k + 1) != h.Inputs[k + 1];
                if (k < 300) earlyWrong += wrong ? 1 : 0; else if (k >= 600) lateWrong += wrong ? 1 : 0;
            }
            Assert.AreEqual(1, pred.ActiveGroup, "group A fits an A player");
            Assert.Greater(earlyWrong, 40, "the whole profile misses every switch");
            Assert.AreEqual(0, lateWrong, "group A predicts every switch");
        }

        /// <summary>
        /// Holding Right across facing flips: the hold guess is emitted as the absolute input (like STANDARD), so the guard
        /// must score it as a hit, not as a missed change, and never switch to STANDARD over it.
        /// </summary>
        [Test]
        public void Guard_ScoresTheHoldAsPredictEmitsIt_AcrossFacingFlips()
        {
            const int right = (int)InputBits.Right;
            var h = new FlippingHistory { Inputs = Alternate(right, right, 1, 120) };
            var pred = new ProfilePredictor("t", null, null, null, new ProfileOptions { Interpolate = false }, false);
            for (int k = 0; k + 1 < h.Inputs.Length; k++)
            {
                h.LastConfirmed = k;
                pred.Predict(h, k + 1);
            }
            Assert.AreEqual(0, pred.MissedChanges + pred.FalseChanges + pred.WrongChanges, "every hold guess was right");
            Assert.AreEqual(0, pred.FramesOnStandard, "no reason to fall back: the guesses equal STANDARD's");
        }

        [Test]
        public void WithoutData_PredictsLikeStandard_AcrossFacingFlips()
        {
            // "Keep the current input" must repeat the absolute input; it used to mirror it on a cross-up.
            const int right = (int)InputBits.Right;
            var h = new FlippingHistory { Inputs = Alternate(right, right, 1, 40) };
            var pred = new ProfilePredictor("t", null, null, null, new ProfileOptions { Interpolate = false }, false);
            var standard = new StandardPredictor();
            for (int k = 0; k + 8 < h.Inputs.Length; k++)
            {
                h.LastConfirmed = k;
                for (int ahead = 1; ahead <= 8; ahead++)
                    Assert.AreEqual(standard.Predict(h, k + ahead), pred.Predict(h, k + ahead), "frame " + k + " +" + ahead);
            }
        }

        /// <summary>Facing flips every 2 frames.</summary>
        sealed class FlippingHistory : IRemoteHistory
        {
            public ushort[] Inputs;
            public int LastConfirmed { get; set; } = -1;
            public ushort Confirmed(int frame) => Inputs[frame];
            public int SituationBefore(int frame) => (frame / 2) % 2 == 0 ? 0 : Situation.FacesLeftBit;
        }

        sealed class FakeHistory : IRemoteHistory
        {
            public ushort[] Inputs;
            public int LastConfirmed { get; set; } = -1;
            public ushort Confirmed(int frame) => Inputs[frame];
            public int SituationBefore(int frame) => 0;   // always the same situation, facing right
        }

        static ushort[] Alternate(int a, int b, int run, int frames)
        {
            var s = new ushort[frames];
            for (int f = 0; f < frames; f++) s[f] = (ushort)((f / run) % 2 == 0 ? a : b);
            return s;
        }

        [Test]
        public void Situation_Scheme2_FitsSevenBits_AndSeesWhenABusyFighterCanAct()
        {
            var m = Record(PersonaAi.Create("RUSHDOWN"), PersonaAi.Create("MASHER"), 71);
            var g = FightGame.Create(m.Settings);
            var seen = new HashSet<int>();
            bool sawSoon = false, sawLater = false;
            for (int f = 0; f < m.Frames; f++)
            {
                for (int p = 0; p < 2; p++)
                {
                    int code = Situation.Of(g.State, p);
                    Assert.Less(Situation.Context(code), 128);
                    seen.Add(Situation.Context(code));
                    var fi = g.State.Fighters[p];
                    if (fi.Action == FighterAction.Hitstun || fi.Action == FighterAction.Blockstun)
                    {
                        int left = fi.Action == FighterAction.Hitstun ? fi.HitstunRemaining : fi.BlockstunRemaining;
                        Assert.AreEqual(left <= 2 ? 0 : left <= 8 ? 1 : 2, Situation.Ready(fi));
                        sawSoon |= left <= 2;
                        sawLater |= left > 8;
                    }
                }
                g.Step(m.Inputs[0][f], m.Inputs[1][f]);
            }
            Assert.IsTrue(sawSoon && sawLater, "the match should contain short and long stun");
            Assert.Greater(seen.Count, 48, "scheme 2 distinguishes more situations than scheme 1's 48");
        }

        [Test]
        public void PredictorNames_RoundTrip()
        {
            foreach (PredictorType k in System.Enum.GetValues(typeof(PredictorType)))
            {
                Assert.IsTrue(InputPredictors.TryParse(InputPredictors.Name(k), out var parsed));
                Assert.AreEqual(k, parsed);
                Assert.AreEqual(InputPredictors.Name(k), InputPredictors.Create(k, null, null).Name);
            }
            Assert.IsTrue(InputPredictors.TryParse("ggpo", out var g));
            Assert.AreEqual(PredictorType.Standard, g);
            Assert.IsFalse(InputPredictors.TryParse("nope", out _));
        }

        [Test]
        public void Profile_SurvivesAFileRoundTrip_WithIdenticalPredictions()
        {
            var train = Record(PersonaAi.Create("SHIMMY"), new CpuAi(), 51);
            var test = Record(PersonaAi.Create("SHIMMY"), new CpuAi(), 52);
            var profile = ProfileOf((train, 0));
            profile.Label = "SHIMMY test";
            byte[] bytes = profile.ToBytes();
            var loaded = InputProfile.FromBytes(bytes);
            CollectionAssert.AreEqual(bytes, loaded.ToBytes());
            Assert.AreEqual("SHIMMY test", loaded.Label);
            Assert.AreEqual(profile.Frames, loaded.Frames);

            var a = Emulate(test, 0, InputPredictors.Create(PredictorType.Player, profile, null), 3);
            var b = Emulate(test, 0, InputPredictors.Create(PredictorType.Player, loaded, null), 3);
            Assert.AreEqual(a.Rollbacks, b.Rollbacks);
            Assert.AreEqual(a.PopPixels, b.PopPixels);
            Assert.Throws<System.IO.InvalidDataException>(() => InputProfile.FromBytes(new byte[16]));
        }

        /// <summary>A profile file that parses but holds impossible values is refused (it would crash the predictor mid-match).</summary>
        [Test]
        public void Profile_WithImpossibleValues_IsRefused()
        {
            var profile = ProfileOf((Record(PersonaAi.Create("SHIMMY"), new CpuAi(), 51), 0));
            byte[] good = profile.ToBytes();
            // Layout: magic, version, label, scheme, frames, streams, node count, then the first node: key, count, (symbol, hits)...
            int firstEntry = 4 + 4 + 1 + (profile.Label ?? "").Length + 4 + 8 + 4 + 4 + 8 + 4;
            Assert.Greater(good.Length, firstEntry + 6);

            byte[] badSymbol = (byte[])good.Clone();
            badSymbol[firstEntry] = 0xFF; badSymbol[firstEntry + 1] = 0xFF;          // symbol 65535 (valid: 0..255)
            byte[] badHits = (byte[])good.Clone();
            badHits[firstEntry + 2] = 0; badHits[firstEntry + 3] = 0; badHits[firstEntry + 4] = 0; badHits[firstEntry + 5] = 0x80;   // hits < 0
            byte[] trailing = new byte[good.Length + 1];
            good.CopyTo(trailing, 0);

            Assert.DoesNotThrow(() => InputProfile.FromBytes(good));
            Assert.Throws<System.IO.InvalidDataException>(() => InputProfile.FromBytes(badSymbol));
            Assert.Throws<System.IO.InvalidDataException>(() => InputProfile.FromBytes(badHits));
            Assert.Throws<System.IO.InvalidDataException>(() => InputProfile.FromBytes(trailing));
        }

        [Test]
        public void Personas_AreReproducible_AndDistinct()
        {
            foreach (var name in new[] { "RUSHDOWN", "ZONER", "TURTLE", "SHIMMY", "MASHER", "METRONOME", "NOISE", "GEN7" })
            {
                var x = Record(PersonaAi.Create(name), new CpuAi(), 61);
                var y = Record(PersonaAi.Create(name), new CpuAi(), 61);
                CollectionAssert.AreEqual(x.Inputs[0], y.Inputs[0], name + " must be reproducible from its seed");
                Assert.AreEqual(name, PersonaAi.Create(name).Name);
            }
            Assert.IsNull(PersonaAi.Create("NOBODY"));
            Assert.IsNull(PersonaAi.Create("GEN0"));

            // Generated players: same id = same style; ids 1 and 6 share an archetype but differ in detail.
            var g1 = PersonaAi.Generated(1);
            var g1Again = PersonaAi.Generated(1);
            var g6 = PersonaAi.Generated(6);
            Assert.AreEqual(g1.ReactMin, g1Again.ReactMin);
            Assert.AreEqual(g1.ButtonHold, g1Again.ButtonHold);
            Assert.AreEqual(g1.Close.Length, g6.Close.Length, "same archetype, same option list");
            Assert.IsFalse(g1.ReactMin == g6.ReactMin && g1.ButtonHold == g6.ButtonHold && g1.WalkMin == g6.WalkMin &&
                           g1.CloseRange == g6.CloseRange, "two generated players should not be identical");
        }

        [Test]
        public void Personas_ActuallyFight()
        {
            // Every hand-made persona deals damage against an idle dummy (so its habits are real game play).
            foreach (var name in new[] { "RUSHDOWN", "ZONER", "TURTLE", "SHIMMY", "MASHER" })
            {
                var ai = PersonaAi.Create(name);
                var g = FightGame.Create(new MatchSettings { Seed = 3, P1Character = Characters.Zen, P2Character = Characters.Zen });
                ai.Reset(0, 3);
                int frames = 0, lowest = SimConstants.MaxHealth;
                while (g.State.RoundIndex == 0 && !g.IsFinished && frames++ < 4000)
                {
                    g.Step(ai.Decide(g.State), 0);
                    lowest = System.Math.Min(lowest, g.State.Fighters[1].Health);
                }
                Assert.Less(lowest, SimConstants.MaxHealth / 2, name + " barely hurt an idle opponent in a round");
            }
        }

        [Test]
        public void NetworkArrivals_WithoutJitterOrLoss_AreAConstantLag()
        {
            // 100 ms ping = 50 ms one way = 3 frames (rounded up); frame delay 2 -> the peer runs 1 frame ahead.
            var a = RollbackEmulator.NetworkArrivals(500, new NetworkCondition("T", 100, 0, 0, 2), 1);
            // Frames 0..1 (filled by the frame delay) go out with the first packet, sent at t = 0.
            for (int f = 0; f < 500; f++) Assert.AreEqual(System.Math.Max(f, 2) + 1, a[f], "frame " + f);
            // Frame delay covering the latency: inputs arrive before they are needed.
            var early = RollbackEmulator.NetworkArrivals(500, new NetworkCondition("T", 100, 0, 0, 4), 1);
            for (int f = 4; f < 500; f++) Assert.LessOrEqual(early[f], f);   // 0..3 (the delay's filler) come with the first packet
            for (int f = 0; f < 4; f++) Assert.AreEqual(3, early[f]);
        }

        [Test]
        public void NetworkArrivals_LossAndJitter_OnlyDelay_AndStayInOrder()
        {
            const int n = 5000;
            var clean = RollbackEmulator.NetworkArrivals(n, new NetworkCondition("T", 160, 0, 0, 2), 3);
            var lossy = RollbackEmulator.NetworkArrivals(n, new NetworkCondition("T", 160, 0, 100, 2), 3);
            var jittery = RollbackEmulator.NetworkArrivals(n, new NetworkCondition("T", 160, 25, 0, 2), 3);
            int delayedByLoss = 0;
            for (int f = 0; f < n; f++)
            {
                Assert.GreaterOrEqual(lossy[f], clean[f]);
                Assert.GreaterOrEqual(jittery[f], clean[f]);
                if (lossy[f] > clean[f]) delayedByLoss++;
                if (f > 0) { Assert.GreaterOrEqual(lossy[f], lossy[f - 1]); Assert.GreaterOrEqual(jittery[f], jittery[f - 1]); }
            }
            // 10% loss: a frame is late only when its first packet is lost (later packets resend it).
            Assert.That(delayedByLoss, Is.InRange(n / 20, n / 5));
            CollectionAssert.AreEqual(lossy, RollbackEmulator.NetworkArrivals(n, new NetworkCondition("T", 160, 0, 100, 2), 3), "seeded");
        }

        [Test]
        public void Distributions_AddUpToTheRollbacks()
        {
            var m = Record(PersonaAi.Create("RUSHDOWN"), PersonaAi.Create("ZONER"), 11);
            foreach (var net in NetworkCondition.RelayPresets(2))
            {
                var s = RollbackEmulator.Run(m.Settings, m.Inputs, m.Frames, 0, new StandardPredictor(),
                                             RollbackEmulator.NetworkArrivals(m.Frames, net, 5));
                Assert.AreEqual(0, s.Desyncs, net.Name);
                int lengths = 0, pops = 0;
                foreach (int c in s.RollbackLengths) lengths += c;
                foreach (int c in s.PopSizes) pops += c;
                Assert.AreEqual(s.Rollbacks, lengths, net.Name);
                Assert.AreEqual(s.Rollbacks, pops, net.Name);
                Assert.LessOrEqual(s.WrongFramesShown, s.ResimulatedFrames);
                Assert.LessOrEqual(s.RollbackLengthQuantile(0.5), s.RollbackLengthQuantile(0.9));
                Assert.LessOrEqual(s.PopQuantile(0.5), s.PopQuantile(0.9));
                Assert.That(s.ShareOfPopsAtLeast(0), Is.EqualTo(s.Rollbacks > 0 ? 1.0 : 0.0));
                if (net.Name != "GOOD") Assert.Greater(s.Rollbacks, 0, net.Name);
            }
        }

        sealed class AlwaysPunch : IInputPredictor
        {
            public string Name => "PUNCH";
            public void BeginMatch() { }
            public ushort Predict(IRemoteHistory h, int frame) => (ushort)InputBits.Punch;
        }

        [Test]
        public void ErrorTypes_StandardOnlyMissesChanges_AndAGuessedPressIsAPhantom()
        {
            var m = Record(PersonaAi.Create("RUSHDOWN"), PersonaAi.Create("ZONER"), 13);
            foreach (var net in NetworkCondition.RelayPresets(2))
            {
                var arrivals = RollbackEmulator.NetworkArrivals(m.Frames, net, 5);
                var s = RollbackEmulator.Run(m.Settings, m.Inputs, m.Frames, 0, new StandardPredictor(), arrivals);
                Assert.AreEqual(s.Rollbacks, s.RollbacksByType[RollbackStats.Missed], net.Name);
                Assert.AreEqual(0, s.RollbacksByType[RollbackStats.Phantom] + s.RollbacksByType[RollbackStats.WrongChange], net.Name);

                var p = RollbackEmulator.Run(m.Settings, m.Inputs, m.Frames, 0, new AlwaysPunch(), arrivals);
                Assert.AreEqual(0, p.Desyncs, net.Name);
                int Types = 0, visible = 0; long frames = 0;
                for (int k = 0; k < RollbackStats.ErrorTypes; k++) { Types += p.RollbacksByType[k]; visible += p.VisibleByType[k]; frames += p.WrongFramesByType[k]; }
                Assert.AreEqual(p.Rollbacks, Types, net.Name);
                Assert.AreEqual(p.VisibleRollbacks, visible, net.Name);
                Assert.AreEqual(p.WrongFramesShown, frames, net.Name);
                if (net.Name != "GOOD") Assert.Greater(p.RollbacksByType[RollbackStats.Phantom], 0, net.Name);   // GOOD never has to guess at delay 2
            }
        }

        [Test]
        public void MarkovBaselines_LearnARhythm_AndWithoutDataAreStandard()
        {
            var train = Record(PersonaAi.Create("METRONOME"), new CpuAi(), 21);
            var test = Record(PersonaAi.Create("METRONOME"), new CpuAi(), 22);
            int standard = Emulate(test, 0, new StandardPredictor(), 3).Rollbacks;
            foreach (MarkovContext c in System.Enum.GetValues(typeof(MarkovContext)))
            {
                var none = new MarkovPredictor(c, null, adapt: false);
                Assert.AreEqual(standard, Emulate(test, 0, none, 3).Rollbacks, c + " without data = STANDARD");
                var trained = new MarkovPredictor(c, new[] { train.Inputs[0] });
                var s = Emulate(test, 0, trained, 3);
                Assert.AreEqual(0, s.Desyncs);
                Assert.LessOrEqual(s.Rollbacks, standard, c.ToString());
            }
            // Only the run length can time a rhythm.
            var run = Emulate(test, 0, new MarkovPredictor(MarkovContext.Run, new[] { train.Inputs[0] }), 3).Rollbacks;
            Assert.Less(run, standard * 0.5, "MARKOV+RUN learns the metronome");
        }
    }
}
