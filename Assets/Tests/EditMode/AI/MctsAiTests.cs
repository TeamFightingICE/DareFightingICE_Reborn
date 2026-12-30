// MctsAiTests.cs
// The port of DareFightingICE's MctsAi23i: every action of the DFI action table really performs its move (or
// movement) through the CommandCenter keys for every character, the AI wins against an idle dummy and against RANDOM,
// uses a varied set of actions, sends nothing outside the fight and is reproducible from its seed.
// Matches use reduced health so they stay short.

using System.Collections.Generic;
using DFIR.Core;
using DFIR.Core.AI;
using DFIR.Core.Sim;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class MctsAiTests
    {
        static FightGame FightingGame(int character, int meter = SimConstants.MaxMeter)
        {
            var g = FightGame.Create(new MatchSettings(1, character, character, 0, meter));
            SimTestUtil.SkipToFighting(g);
            return g;
        }

        /// <summary>Types an action's keys for P1 (facing right) and reports the first non-idle state it reached.</summary>
        static Fighter Perform(FightGame g, DfiAction a, out int moveId)
        {
            var cc = new DfiCommandCenter();
            var f = g.State.Fighters[0];
            cc.CommandCall(a, f.Facing);
            moveId = -1;
            while (cc.GetSkillFlag())
            {
                g.Step(cc.GetSkillKey(), 0);
                if (f.Action == FighterAction.Attack && moveId < 0) moveId = f.MoveId;
            }
            return f;
        }

        static IEnumerable<TestCaseData> Characters_()
        {
            for (int c = 0; c < Characters.Count; c++) yield return new TestCaseData(c).SetName("Actions_" + Characters.Get(c).Name);
        }

        [TestCaseSource(nameof(Characters_))]
        public void EveryAction_PerformsItsMove(int character)
        {
            var def = Characters.Get(character);
            var ground = new List<DfiAction> { DfiActions.Super };
            ground.AddRange(DfiActions.Ground);
            foreach (var a in ground)
            {
                var g = FightingGame(character);
                var f = Perform(g, a, out int moveId);
                string what = def.Name + " " + a.Name;
                switch (a.Name)
                {
                    case "FORWARD_WALK": Assert.AreEqual(FighterAction.WalkForward, f.Action, what); break;
                    case "STAND_GUARD": Assert.AreEqual(FighterAction.WalkBackward, f.Action, what + " (holding back)"); break;
                    case "CROUCH_GUARD": Assert.AreEqual(FighterAction.Crouch, f.Action, what); break;
                    case "JUMP": case "FOR_JUMP": case "BACK_JUMP": Assert.AreEqual(FighterAction.Prejump, f.Action, what); break;
                    case "PARRY": Assert.AreEqual(FighterAction.Parry, f.Action, what); Assert.IsFalse(f.ParryLow); break;
                    case "CROUCH_PARRY": Assert.AreEqual(FighterAction.Parry, f.Action, what); Assert.IsTrue(f.ParryLow); break;
                    default: Assert.AreEqual(DfiActions.MoveIdOf(def, a), moveId, what); break;
                }
            }

            foreach (var a in DfiActions.Air)
            {
                var g = FightingGame(character);
                g.Step((ushort)InputBits.Up, 0);
                SimTestUtil.Run(g, SimConstants.PreJumpFrames + 2);
                Assert.AreEqual(FighterAction.Jump, g.State.Fighters[0].Action);
                var f = Perform(g, a, out int moveId);
                if (a.Type == DfiActionType.Parry) Assert.AreEqual(FighterAction.Parry, f.Action, def.Name + " " + a.Name);
                else Assert.AreEqual(DfiActions.MoveIdOf(def, a), moveId, def.Name + " " + a.Name);
            }
        }

        static FightGame Play(IFighterAI p1, IFighterAI p2, int seed, int c1, int c2, int health, List<uint> checksums = null,
                              System.Action<GameState> observe = null)
        {
            var g = FightGame.Create(new MatchSettings(seed, c1, c2, health));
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
        public void Mcts_BeatsIdleDummy_ByKO()
        {
            var ai = new MctsAi();
            var g = Play(ai, null, 3, Characters.Zen, Characters.Zen, 150);
            for (int r = 0; r < 3; r++)
            {
                Assert.AreEqual(Outcome.P1, g.State.RoundWinners[r], "round " + (r + 1));
                Assert.AreEqual(RoundEndCause.KO, g.State.RoundCause[r], "round " + (r + 1));
            }
            Assert.Greater(ai.Searches, 0);
        }

        [Test]
        public void Mcts_AgainstCpu_UsesAVariedToolkit()
        {
            var used = new HashSet<int>();
            var ai = new MctsAi(200);
            var g = Play(ai, new CpuAi(), 5, Characters.Garnet, Characters.Zen, 400,
                         observe: s => { if (s.Fighters[0].Action == FighterAction.Attack) used.Add(s.Fighters[0].MoveId); });
            TestContext.Out.WriteLine($"moves used {used.Count}, searches {ai.Searches}, simulated frames {ai.SimulatedFrames}, match frames {g.Frame}");
            Assert.GreaterOrEqual(used.Count, 8, "a varied set of moves");
            Assert.Greater(g.State.RoundWins[0], g.State.RoundWins[1], "MCTS200 beats the CPU");
        }

        [TestCase(Characters.Lud, Characters.Nez)]
        [TestCase(Characters.Nez, Characters.Garnet)]
        public void Mcts_BeatsRandom(int mctsCharacter, int randomCharacter)
        {
            int won = 0, lost = 0;
            for (int seed = 1; seed <= 2; seed++)
            {
                var g = Play(new MctsAi(), new RandomAi(), seed, mctsCharacter, randomCharacter, 200);
                won += g.State.RoundWins[0];
                lost += g.State.RoundWins[1];
            }
            Assert.Greater(won, lost * 2, $"MCTS {won} rounds, RANDOM {lost}");
        }

        [Test]
        public void SameSeed_SameMatch()
        {
            var first = new List<uint>();
            var second = new List<uint>();
            Play(new MctsAi(), new CpuAi(), 7, Characters.Garnet, Characters.Lud, 100, first);
            Play(new MctsAi(), new CpuAi(), 7, Characters.Garnet, Characters.Lud, 100, second);
            CollectionAssert.AreEqual(first, second);
        }

        [Test]
        public void SendsNothingOutsideFighting_AndIsRegistered()
        {
            Assert.IsTrue(AiRegistry.Contains("MCTS"));
            Assert.AreEqual("MCTS", AiRegistry.Create("mcts").Name);
            Assert.AreEqual(200, ((MctsAi)AiRegistry.Create("MCTS200")).IterationLimit);
            Assert.AreEqual("MCTS200", AiRegistry.Create("MCTS200").Name);
            var g = FightGame.Create(new MatchSettings(1));
            var ai = new MctsAi();
            ai.Reset(0, 1);
            for (int i = 0; i < 50; i++) Assert.AreEqual(0, ai.Decide(g.State));
        }

        [Test]
        public void CommandCenter_TurnsKeysAroundForAFighterFacingLeft()
        {
            var cc = new DfiCommandCenter();
            var qcf = System.Array.Find(DfiActions.Ground, a => a.Name == "STAND_D_DF_FA");
            cc.CommandCall(qcf, -1);
            Assert.AreEqual((ushort)InputBits.Down, cc.GetSkillKey());
            Assert.AreEqual((ushort)(InputBits.Down | InputBits.Left), cc.GetSkillKey());
            Assert.AreEqual((ushort)(InputBits.Left | InputBits.Punch), cc.GetSkillKey());
            Assert.IsFalse(cc.GetSkillFlag());
            Assert.AreEqual(0, cc.GetSkillKey());
        }
    }
}
