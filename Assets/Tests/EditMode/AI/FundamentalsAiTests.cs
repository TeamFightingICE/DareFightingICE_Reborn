// FundamentalsAiTests.cs
// The scripted "FUNDAMENTALS" AI: crouch-blocks lows by default, blocks a slow overhead it saw coming (but not a
// fast one), techs some normal throws, beats RANDOM and the CPU, and is reproducible from its seed.

using System.Collections.Generic;
using DFIR.Core;
using DFIR.Core.AI;
using DFIR.Core.Sim;
using NUnit.Framework;
using static DFIR.Tests.SimTestUtil;

namespace DFIR.Tests
{
    public class FundamentalsAiTests
    {
        static FightGame Play(IFighterAI p1, IFighterAI p2, int seed, int c1, int c2, int health = 200, List<uint> checksums = null)
        {
            var g = FightGame.Create(new MatchSettings(seed, c1, c2, health));
            p1.Reset(0, seed);
            p2.Reset(1, seed);
            int guard = 0;
            while (!g.IsFinished)
            {
                Assert.IsTrue(guard++ < 30000, "match did not finish");
                ushort a = p1.Decide(g.State), b = p2.Decide(g.State);
                g.Step(a, b);
                checksums?.Add(g.Checksum());
            }
            return g;
        }

        [Test]
        public void IsRegistered() => Assert.AreEqual("FUNDAMENTALS", AiRegistry.Create("fundamentals").Name);

        [Test]
        public void BeatsRandom_WithEveryCharacter_AndTheCpuOverall()
        {
            int wonCpu = 0, lostCpu = 0;
            for (int c = 0; c < Characters.Count; c++)
            {
                int won = 0, lost = 0;
                for (int seed = 1; seed <= 40; seed++)   // wins vary a lot per seed: fewer seeds made this test a coin flip
                {
                    var g = Play(new FundamentalsAi(), new RandomAi(), seed, c, (c + seed) % Characters.Count);
                    won += g.State.RoundWins[0]; lost += g.State.RoundWins[1];
                    g = Play(new CpuAi(), new FundamentalsAi(), seed, (c + seed) % Characters.Count, c);
                    wonCpu += g.State.RoundWins[1]; lostCpu += g.State.RoundWins[0];
                }
                Assert.Greater(won, lost * 3, $"{Characters.Get(c).Name} vs RANDOM {won}-{lost}");
            }
            // Per character it ranges from about even (ZEN, NEZ) to 80%+ (GARNET, LUD); ~2:1 overall.
            Assert.Greater(wonCpu, lostCpu * 3 / 2, $"vs CPU {wonCpu}-{lostCpu}");
        }

        [Test]
        public void SameSeed_SameMatch()
        {
            var first = new List<uint>();
            var second = new List<uint>();
            Play(new FundamentalsAi(), new FundamentalsAi(), 5, Characters.Garnet, Characters.Lud, 120, first);
            Play(new FundamentalsAi(), new FundamentalsAi(), 5, Characters.Garnet, Characters.Lud, 120, second);
            CollectionAssert.AreEqual(first, second);
        }

        [Test]
        public void GuardRule_CrouchesByDefault_StandsAgainstOverheadsAndJumps()
        {
            Assert.IsFalse(FundamentalsAi.StandBlock(Characters.Zen, FighterAction.Attack, DFIMoves.CrouchFB, false), "sweep (low)");
            Assert.IsFalse(FundamentalsAi.StandBlock(Characters.Zen, FighterAction.Attack, DFIMoves.StandB, false), "mid");
            Assert.IsFalse(FundamentalsAi.StandBlock(Characters.Zen, FighterAction.Idle, 0, false), "nothing seen");
            Assert.IsTrue(FundamentalsAi.StandBlock(Characters.Zen, FighterAction.Attack, DFIMoves.QcbA, false), "Flip Kick (overhead)");
            Assert.IsTrue(FundamentalsAi.StandBlock(Characters.Lud, FighterAction.Attack, DFIMoves.DpA, false), "Hammer Fist (overhead projectile)");
            Assert.IsTrue(FundamentalsAi.StandBlock(Characters.Garnet, FighterAction.Jump, 0, true), "jump-in");
        }

        [Test]
        public void CrouchBlocking_BeatsRandomOverAFullMatch()
        {
            // RANDOM mashes fast lows and mids at full health; FUNDAMENTALS blocks them and wins the match.
            var g = Play(new RandomAi(), new FundamentalsAi(), 4, Characters.Garnet, Characters.Zen, 400);
            Assert.Greater(g.State.RoundWins[1], g.State.RoundWins[0]);
        }
    }
}
