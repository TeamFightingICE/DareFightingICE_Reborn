// EndToEndTests.cs
// Whole-match tests with scripted "bots" that deliberately hit the rare paths (throws,
// uppercuts, fireballs, sweeps, jump-ins, blocking): determinism, save/load at many points
// (mid-hitstop, mid-projectile, round transitions), GGPO's sync test and a speed sanity check.

using System.Collections.Generic;
using System.Diagnostics;
using DFIR.Core;
using DFIR.Core.Sim;
using DFIR.Netcode;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class EndToEndTests
    {
        /// <summary>Plays a fixed rotation of plans that reads the game state (deterministic).</summary>
        sealed class ScriptedBot
        {
            readonly int player, period;
            int t;

            public ScriptedBot(int player, int period) { this.player = player; this.period = period; }

            public ushort Next(GameState s)
            {
                t++;
                var me = s.Fighters[player];
                var them = s.Fighters[1 - player];
                ushort fwd = me.Facing > 0 ? SimTestUtil.Right : SimTestUtil.Left;
                ushort back = me.Facing > 0 ? SimTestUtil.Left : SimTestUtil.Right;
                int dist = System.Math.Abs(them.X - me.X) / SimConstants.SubPixelsPerPixel;
                int step = t % period;

                switch ((t / period) % 7)
                {
                    case 0: // walk in and throw (back + punch)
                        if (dist >= 90) return fwd;
                        return step % 2 == 0 ? (ushort)(back | SimTestUtil.P) : (ushort)0;
                    case 1: // projectile (punch / kick) or super: down, down-forward, forward + button
                    {
                        ushort b = (t / period / 7) % 3 == 0 ? SimTestUtil.S : step % 24 < 12 ? SimTestUtil.P : SimTestUtil.K;
                        if (step % 12 < 3) return SimTestUtil.Down;
                        if (step % 12 < 6) return (ushort)(SimTestUtil.Down | fwd);
                        if (step % 12 < 8) return (ushort)(fwd | b);
                        return 0;
                    }
                    case 2: // rising special: forward, down, down-forward + kick
                        if (step % 12 < 2) return fwd;
                        if (step % 12 < 4) return SimTestUtil.Down;
                        if (step % 12 < 6) return (ushort)(SimTestUtil.Down | fwd | SimTestUtil.K);
                        return 0;
                    case 3: // jump in with a kick
                        if (step % 30 < 3) return (ushort)(SimTestUtil.Up | fwd);
                        return step % 30 > 12 && step % 30 < 15 ? SimTestUtil.K : (ushort)0;
                    case 4: // sweep when close, otherwise walk in
                        return dist < 120 ? (ushort)(SimTestUtil.Down | fwd | SimTestUtil.K) : fwd;
                    case 5: // block (crouch and stand alternating), with the odd parry tap
                        if (step % 40 == 10) return SimTestUtil.Parry;
                        return step % 40 < 20 ? back : (ushort)(back | SimTestUtil.Down);
                    default: // pressure with punches and kicks
                        if (dist > 90) return fwd;
                        return step % 6 == 0 ? SimTestUtil.P : step % 17 == 0 ? SimTestUtil.K : (ushort)0;
                }
            }
        }

        sealed class Coverage
        {
            public bool Projectile, Throw, Knockdown, Hitstop, Blocked, RoundOver, KO;

            public void Observe(GameState s)
            {
                for (int i = 0; i < 2; i++)
                {
                    var f = s.Fighters[i];
                    Projectile |= s.Projectiles[i].Active;
                    Throw |= f.Action == FighterAction.BeingThrown;
                    Knockdown |= f.Action == FighterAction.Knockdown;
                    Blocked |= f.BlockstunRemaining > 0;
                    KO |= f.IsKO;
                }
                Hitstop |= s.Hitstop > 0;
                RoundOver |= s.Phase == MatchPhase.RoundOver;
            }
        }

        /// <summary>Plays a bot match to the end, returning the per-frame inputs and checksums.</summary>
        static FightGame PlayBotMatch(int seed, List<ushort> p1, List<ushort> p2, List<uint> checksums, Coverage cov = null)
        {
            var g = FightGame.Create(new MatchSettings(seed));
            var b1 = new ScriptedBot(0, 90 + seed % 7);
            var b2 = new ScriptedBot(1, 70 + seed % 11);
            int guard = 0;
            while (!g.IsFinished)
            {
                Assert.IsTrue(guard++ < 30000, "match did not finish");
                ushort i1 = b1.Next(g.State), i2 = b2.Next(g.State);
                g.Step(i1, i2);
                p1?.Add(i1);
                p2?.Add(i2);
                checksums?.Add(g.Checksum());
                cov?.Observe(g.State);
            }
            return g;
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void BotMatch_HitsRarePaths_ThreeRounds_AndIsDeterministic(int seed)
        {
            var in1 = new List<ushort>();
            var in2 = new List<ushort>();
            var sums = new List<uint>();
            var cov = new Coverage();
            var g = PlayBotMatch(seed, in1, in2, sums, cov);

            Assert.IsTrue(cov.Projectile, "no fireball was thrown");
            Assert.IsTrue(cov.Throw, "no throw connected");
            Assert.IsTrue(cov.Knockdown, "nobody was knocked down");
            Assert.IsTrue(cov.Hitstop, "no hitstop happened");
            Assert.IsTrue(cov.Blocked, "nothing was blocked");
            Assert.IsTrue(cov.RoundOver);

            // Exactly three rounds, every one decided, and the match result follows the round wins.
            var s = g.State;
            for (int r = 0; r < SimConstants.RoundsPerMatch; r++)
                Assert.AreNotEqual(Outcome.None, s.RoundWinners[r], "round " + (r + 1) + " not played");
            Outcome expected = s.RoundWins[0] > s.RoundWins[1] ? Outcome.P1 : s.RoundWins[1] > s.RoundWins[0] ? Outcome.P2 : Outcome.Draw;
            Assert.AreEqual(expected, s.MatchWinner);

            // Re-run from the recorded inputs: identical checksum every frame.
            var replay = FightGame.Create(new MatchSettings(seed));
            for (int f = 0; f < in1.Count; f++)
            {
                replay.Step(in1[f], in2[f]);
                Assert.AreEqual(sums[f], replay.Checksum(), "diverged at frame " + f);
            }
        }

        [Test]
        public void SaveLoad_AtManyPoints_ContinuesIdentically()
        {
            var in1 = new List<ushort>();
            var in2 = new List<ushort>();
            var sums = new List<uint>();
            PlayBotMatch(5, in1, in2, sums);

            // Take snapshots along a second identical run, restore each into a fresh game and continue.
            var g = FightGame.Create(new MatchSettings(5));
            var cov = new Coverage();
            int restored = 0;
            for (int f = 0; f < in1.Count; f++)
            {
                if (f % 37 == 0)
                {
                    byte[] snap = g.SaveState();
                    cov.Observe(g.State);
                    var copy = FightGame.Create(new MatchSettings(5));
                    copy.LoadState(snap);
                    Assert.AreEqual(g.Checksum(), copy.Checksum(), "restore differs at frame " + f);
                    int end = System.Math.Min(in1.Count, f + 150);
                    for (int k = f; k < end; k++)
                    {
                        copy.Step(in1[k], in2[k]);
                        Assert.AreEqual(sums[k], copy.Checksum(), $"snapshot {f}: diverged at frame {k}");
                    }
                    restored++;
                }
                g.Step(in1[f], in2[f]);
            }
            Assert.IsTrue(restored > 100);
            Assert.IsTrue(cov.Hitstop, "no snapshot was taken during hitstop");
            Assert.IsTrue(cov.Projectile, "no snapshot was taken with a fireball in flight");
            Assert.IsTrue(cov.RoundOver, "no snapshot was taken during a round transition");
        }

        [Test]
        public void GgpoSyncTest_BotMatch_NoDesync()
        {
            using (new NetcodeTestUtil.TempWorkingDirectory())
            {
                var game = FightGame.Create(new MatchSettings(9));
                var session = GgpoSyncTestSession.Create(game, 8);
                var b1 = new ScriptedBot(0, 95);
                var b2 = new ScriptedBot(1, 77);
                try
                {
                    int guard = 0;
                    while (session.Status != SessionStatus.Finished)
                    {
                        Assert.IsTrue(guard++ < 30000, "match did not finish");
                        session.Poll();
                        session.AdvanceFrame(b1.Next(game.State), b2.Next(game.State));
                        Assert.AreNotEqual(SessionStatus.Desynced, session.Status, "desync at frame " + session.FirstDesyncFrame);
                    }
                    Assert.IsTrue(session.VerifiedFrames > 1000);
                }
                finally
                {
                    session.Dispose();
                }
            }
        }

        [Test]
        public void FullMatchWithSaveEveryFrame_IsFast()
        {
            var sw = Stopwatch.StartNew();
            var g = FightGame.Create(new MatchSettings(4));
            var b1 = new ScriptedBot(0, 90);
            var b2 = new ScriptedBot(1, 70);
            while (!g.IsFinished)
            {
                g.Step(b1.Next(g.State), b2.Next(g.State));
                g.SaveState();
            }
            sw.Stop();
            Assert.Less(sw.ElapsedMilliseconds, 2000, "a whole match + a snapshot per frame took " + sw.ElapsedMilliseconds + " ms");
        }
    }
}
