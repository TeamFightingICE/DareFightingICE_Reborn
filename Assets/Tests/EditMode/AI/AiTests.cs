// AiTests.cs
// Built-in AIs and the registry: CPU actually fights (wins against an idle dummy, uses its
// specials and throws), every AI is reproducible from its seed, and a full CPU-vs-CPU series
// match always plays exactly three rounds.

using System.Collections.Generic;
using DFIR.Core.AI;
using DFIR.Core.Sim;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class AiTests
    {
        static FightGame Play(IFighterAI p1, IFighterAI p2, int seed, List<uint> checksums = null,
                              System.Action<GameState> observe = null)
        {
            var g = FightGame.Create(new MatchSettings(seed));
            p1?.Reset(0, seed);
            p2?.Reset(1, seed);
            int guard = 0;
            while (!g.IsFinished)
            {
                Assert.IsTrue(guard++ < 30000, "match did not finish");
                ushort a = p1 != null ? p1.Decide(g.State) : (ushort)0;
                ushort b = p2 != null ? p2.Decide(g.State) : (ushort)0;
                g.Step(a, b);
                checksums?.Add(g.Checksum());
                observe?.Invoke(g.State);
            }
            return g;
        }

        [Test]
        public void Registry_HasBuiltIns_AndCreatesFreshInstances()
        {
            Assert.IsTrue(AiRegistry.Contains("CPU"));
            Assert.IsTrue(AiRegistry.Contains("random"), "names are case-insensitive");
            Assert.IsNull(AiRegistry.Create("NO SUCH AI"));
            Assert.IsNull(AiRegistry.Create(null));
            Assert.AreNotSame(AiRegistry.Create("CPU"), AiRegistry.Create("CPU"));
            Assert.AreEqual("CPU", AiRegistry.Create("cpu").Name);
        }

        [Test]
        public void Registry_RegisterAddsReplacesAndRemoves()
        {
            int before = AiRegistry.Names.Count;
            try
            {
                AiRegistry.Register("TEST DUMMY", () => new RandomAi());
                Assert.AreEqual(before + 1, AiRegistry.Names.Count);
                AiRegistry.Register("test dummy", () => new CpuAi());
                Assert.AreEqual(before + 1, AiRegistry.Names.Count, "same name replaces");
                Assert.IsInstanceOf<CpuAi>(AiRegistry.Create("TEST DUMMY"));
            }
            finally
            {
                // The registry is global: don't leave the dummy on the character select screen.
                AiRegistry.Unregister("TEST DUMMY");
            }
            Assert.AreEqual(before, AiRegistry.Names.Count);
        }

        [Test]
        public void Cpu_BeatsIdleDummy_ByKO()
        {
            var g = Play(new CpuAi(), null, 3);
            Assert.AreEqual(Outcome.P1, g.State.MatchWinner);
            Assert.AreEqual(3, g.State.RoundWins[0], "all three rounds are still played and won");
            for (int r = 0; r < 3; r++) Assert.AreEqual(RoundEndCause.KO, g.State.RoundCause[r]);
        }

        [Test]
        public void Cpu_AsPlayer2_AlsoWins()
        {
            var g = Play(null, new CpuAi(), 4);
            Assert.AreEqual(Outcome.P2, g.State.MatchWinner);
        }

        [Test]
        public void CpuVsCpu_UsesItsToolkit_AndPlaysThreeRounds()
        {
            bool fireball = false, throwSeen = false, knockdown = false, blocked = false;
            var g = Play(new CpuAi(), new CpuAi(), 7, null, s =>
            {
                for (int i = 0; i < 2; i++)
                {
                    fireball |= s.Projectiles[i].Active;
                    throwSeen |= s.Fighters[i].Action == FighterAction.BeingThrown;
                    knockdown |= s.Fighters[i].Action == FighterAction.Knockdown;
                    blocked |= s.Fighters[i].BlockstunRemaining > 0;
                }
            });
            Assert.IsTrue(fireball, "no fireball");
            Assert.IsTrue(throwSeen, "no throw");
            Assert.IsTrue(knockdown, "no knockdown");
            Assert.IsTrue(blocked, "never blocked");
            for (int r = 0; r < 3; r++) Assert.AreNotEqual(Outcome.None, g.State.RoundWinners[r]);
        }

        [TestCase("CPU", "CPU")]
        [TestCase("RANDOM", "CPU")]
        [TestCase("RANDOM", "RANDOM")]
        public void SameSeed_SameMatch(string a, string b)
        {
            var first = new List<uint>();
            var second = new List<uint>();
            Play(AiRegistry.Create(a), AiRegistry.Create(b), 11, first);
            Play(AiRegistry.Create(a), AiRegistry.Create(b), 11, second);
            CollectionAssert.AreEqual(first, second);
        }

        [Test]
        public void DifferentSeeds_DifferentMatches()
        {
            var first = new List<uint>();
            var second = new List<uint>();
            Play(new CpuAi(), new CpuAi(), 1, first);
            Play(new CpuAi(), new CpuAi(), 2, second);
            CollectionAssert.AreNotEqual(first, second);
        }

        [Test]
        public void Ai_SendsNothingOutsideFighting()
        {
            var g = FightGame.Create(new MatchSettings(1));
            var ai = new CpuAi();
            ai.Reset(0, 1);
            Assert.AreEqual(MatchPhase.RoundIntro, g.State.Phase);
            for (int i = 0; i < 50; i++) Assert.AreEqual(0, ai.Decide(g.State));
        }

        [Test]
        public void Cpu_TechsSomeNormalThrows_ButNeverACommandGrab()
        {
            // Count throws the CPU was caught by and how many ended in a tech (both fighters in blockstun).
            int normal = 0, normalTeched = 0, grabs = 0, grabsTeched = 0;
            for (int seed = 1; seed <= 24; seed++)   // 24: throw protection after stun (0.1.96) halved the throws per match
            {
                var g = FightGame.Create(new MatchSettings(seed, Characters.Lud, seed % Characters.Count));
                var p1 = new CpuAi(); var p2 = new CpuAi();
                p1.Reset(0, seed); p2.Reset(1, seed);
                var was = new FighterAction[2]; var command = new bool[2];
                while (!g.IsFinished)
                {
                    g.Step(p1.Decide(g.State), p2.Decide(g.State));
                    for (int i = 0; i < 2; i++)
                    {
                        var f = g.State.Fighters[i]; var o = g.State.Fighters[1 - i];
                        if (f.Action == FighterAction.BeingThrown && was[i] != FighterAction.BeingThrown)
                        {
                            command[i] = o.Action == FighterAction.Attack && Characters.Get(o.CharacterId).GetMove(o.MoveId).CommandGrab;
                            if (command[i]) grabs++; else normal++;
                        }
                        if (was[i] == FighterAction.BeingThrown && f.Action == FighterAction.Blockstun)
                            if (command[i]) grabsTeched++; else normalTeched++;
                        was[i] = f.Action;
                    }
                }
            }
            Assert.Greater(normal, 50, "not enough throws to measure");
            Assert.Greater(grabs, 0, "LUD never landed a command grab");
            Assert.AreEqual(0, grabsTeched, "command grabs can't be teched");
            Assert.That(normalTeched * 100 / normal, Is.InRange(15, 50), $"teched {normalTeched} of {normal}");
        }

        /// <summary>M-AI-2: a generated player's reaction spread comes from its archetype's (it was taken after ReactMin changed).</summary>
        [Test]
        public void GeneratedPersonas_KeepTheirArchetypesReactionSpread()
        {
            string[] archetypes = { "RUSHDOWN", "ZONER", "TURTLE", "SHIMMY", "MASHER" };
            for (int id = 1; id <= 100; id++)
            {
                var a = ((PersonaAi)PersonaAi.Create(archetypes[(id - 1) % 5])).Style;
                var g = PersonaAi.Generated(id);
                int spread = g.ReactMax - g.ReactMin;
                Assert.That(spread, Is.InRange(0, System.Math.Max(1, a.ReactMax - a.ReactMin + 2)), "GEN" + id);
            }
        }

        /// <summary>M-AI-1: a persona that is hit drops what it was typing and guards (its queue used to run on).</summary>
        [Test]
        public void Stunned_ClearsTheQueuedInputs()
        {
            Assert.IsTrue(AiState.Stunned(new Fighter { Action = FighterAction.Blockstun }));
            Assert.IsTrue(AiState.Stunned(new Fighter { Action = FighterAction.Knockdown }));
            Assert.IsFalse(AiState.Stunned(new Fighter { Action = FighterAction.Idle }));
            Assert.IsFalse(AiState.Stunned(new Fighter { Action = FighterAction.BeingThrown }), "throws have their own (tech) handling");
        }
    }
}
