// LlmTests.cs
// The FightingLLM port: the prompt's layout and DFI-style values, both reply parsers (chat "- MOVE" lines and the
// local model's matching with DASH as fallback), and LlmAi's loop against a fake model (15-frame delay, random first
// move, one question at a time, queued moves, failures, no input while waiting). The HTTP part: LlmHttpBackendTests.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DFIR.Core;
using DFIR.Core.AI;
using DFIR.Core.AI.Llm;
using DFIR.Core.Sim;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class LlmTests
    {
        sealed class FakeModel : ILlmBackend
        {
            public readonly List<string> Prompts = new List<string>();
            public Func<string, Task<string>> Reply = p => Task.FromResult("- STAND_A");
            public string Label => "FAKE";
            public bool LocalFormat { get; set; }
            public Task<string> Ask(string prompt, CancellationToken cancel) { Prompts.Add(prompt); return Reply(prompt); }
        }

        static FightGame Fighting()
        {
            var g = FightGame.Create(new MatchSettings(1));
            while (g.Phase != MatchPhase.Fighting) g.Step(0, 0);
            return g;
        }

        static LlmFrame Frame(FightGame g) => LlmPrompt.Capture(g.State, new List<SimBox>());

        // ---- Prompt ----

        [Test]
        public void Prompt_NumbersAreInvariant_EvenOnASwedishPc()
        {
            var f = Frame(Fighting());
            f.FrameNum = -5;   // negative numbers (speeds) must stay JSON: '-', not U+2212
            var old = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("sv-SE");
                string p = LlmPrompt.Build(f, 0);
                StringAssert.Contains("\"frame num\": -5", p);
                StringAssert.DoesNotContain("\u2212", p);
            }
            finally { System.Globalization.CultureInfo.CurrentCulture = old; }
        }

        [Test]
        public void ParseLocal_LongHallucination_IsFastAndFallsBack()
        {
            string junk = new string('A', 20000);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.AreEqual(LlmReply.LocalFallback, LlmReply.ParseLocal(junk));
            Assert.Less(clock.ElapsedMilliseconds, 500);
        }

        [Test]
        public void Prompt_HasFightingLlmLayout()
        {
            var g = Fighting();
            string p = LlmPrompt.Build(Frame(g), 0);
            StringAssert.StartsWith("You are the best in a 2D fighting game.\n\n{\n    \"opponent\": {\n        \"remaining frames\": ", p);
            StringAssert.EndsWith("\n}\n----\nReply with only one move. Follow ZONING fighting style. And explain why you choose it.", p);
            StringAssert.Contains("\n    \"self\": {\n", p);
            StringAssert.Contains("\n    \"frame num\": ", p);
            StringAssert.Contains("\"position\": {\n            \"left\": ", p);
            StringAssert.Contains("\"projectiles\": []", p);
            Assert.Less(p.IndexOf("\"opponent\"", StringComparison.Ordinal), p.IndexOf("\"self\"", StringComparison.Ordinal));
        }

        [Test]
        public void Prompt_ValuesInDfiUnits()
        {
            var g = Fighting();
            var f = Frame(g);
            Assert.AreEqual(SimConstants.MaxHealth, f.P1.Hp);
            Assert.AreEqual("STAND", f.P1.Action);
            Assert.AreEqual("STAND", f.P1.State);
            Assert.That(f.P1.Bottom, Is.InRange(600, 640), "feet near DFI's floor");
            Assert.Less(f.P1.Top, f.P1.Bottom, "y grows downwards");
            Assert.Less(f.P1.Right, f.P2.Left, "P1 starts left of P2");
            Assert.That(f.P1.Left, Is.InRange(0, 960));
            Assert.That(f.P2.Right, Is.InRange(0, 960));
            Assert.AreEqual(g.State.PhaseFrame, f.FrameNum, "frames since the fight started");
        }

        [Test]
        public void Prompt_ShowsMovesAndProjectiles()
        {
            var g = Fighting();
            // ZEN's fireball: quarter circle forward + punch, then wait for the projectile.
            g.Step((ushort)InputBits.Down, 0);
            g.Step((ushort)(InputBits.Down | InputBits.Right), 0);
            g.Step((ushort)(InputBits.Right | InputBits.Punch), 0);
            Assert.AreEqual("STAND_D_DF_FA", Frame(g).P1.Action);
            Assert.Greater(Frame(g).P1.RemainingFrames, 0);
            for (int i = 0; i < 60 && !g.State.Projectiles[0].Active; i++) g.Step(0, 0);
            var f = Frame(g);
            Assert.IsTrue(f.P1.HasProjectile);
            Assert.Greater(f.P1.ProjectileDamage, 0);
            Assert.Greater(f.P1.ProjectileSpeedX, 0, "moving right");
            string p = LlmPrompt.Build(f, 1);   // from P2's side the fireball is the opponent's
            StringAssert.Contains("\"projectiles\": [\n            {\n                \"damage\": ", p);
        }

        [Test]
        public void Training_WrapsWholePrompt()
        {
            Assert.AreEqual("Instruction:" + LlmPrompt.DefaultInstruction + "\nInput:PROMPT\nOutput:\n", LlmPrompt.Training("PROMPT"));
        }

        // ---- Replies ----

        [Test]
        public void ParseChat_TakesDashLines()
        {
            CollectionAssert.AreEqual(new[] { "STAND_A", "CROUCH_B" }, LlmReply.ParseChat("I pick:\n- STAND_A\n- CROUCH_B\nbecause"));
            CollectionAssert.AreEqual(new[] { "STAND_D_DF_FA because it is a fireball" },
                                      LlmReply.ParseChat("- STAND_D_DF_FA because it is a fireball."));
            Assert.IsEmpty(LlmReply.ParseChat("STAND_A"));
            Assert.IsEmpty(LlmReply.ParseChat(""));
        }

        [Test]
        public void ParseLocal_MatchesLikeLlmLocal()
        {
            Assert.AreEqual("STAND_A", LlmReply.ParseLocal("STAND_A\n"));
            Assert.AreEqual("CROUCH_B", LlmReply.ParseLocal("crouch_b"));
            Assert.AreEqual("JUMP", LlmReply.ParseLocal("i will JUMP now"));
            Assert.AreEqual("STAND_FA", LlmReply.ParseLocal("STAND_F"), "fuzzy");
            Assert.AreEqual("DASH", LlmReply.ParseLocal(""));
            Assert.AreEqual("DASH", LlmReply.ParseLocal("??"));
        }

        [Test]
        public void SequenceMatcher_CountsLikeDifflib()
        {
            Assert.AreEqual(4, LlmReply.MatchingCharacters("abcd", "abcd"));
            Assert.AreEqual(4, LlmReply.MatchingCharacters("abxcd", "abcd"));   // "ab", then "cd"
            Assert.AreEqual(0, LlmReply.MatchingCharacters("abc", "xyz"));
        }

        [Test]
        public void EveryActionName_IsTypeable()
        {
            foreach (string a in LlmActions.AgentActions) Assert.IsNotNull(LlmActions.Find(a), a);
            foreach (string a in LlmActions.CommandableActions) Assert.IsNotNull(LlmActions.Find(a), a);
            Assert.IsNull(LlmActions.Find("FLY"));
        }

        // ---- The agent loop ----

        static (FightGame g, LlmAi ai, FakeModel model) Setup(Func<string, Task<string>> reply = null, bool local = false)
        {
            var model = new FakeModel { LocalFormat = local };
            if (reply != null) model.Reply = reply;
            var ai = new LlmAi(model);
            ai.Reset(0, 1);
            var g = FightGame.Create(new MatchSettings(1));
            return (g, ai, model);
        }

        static void Run(FightGame g, IFighterAI ai, int frames, List<ushort> inputs = null)
        {
            for (int i = 0; i < frames; i++)
            {
                ushort k = ai.Decide(g.State);
                inputs?.Add(k);
                g.Step(k, 0);
            }
        }

        [Test]
        public void Agent_RandomFirstMove_ThenAsks_ThenPlaysAnswer()
        {
            var (g, ai, model) = Setup();
            for (int i = 0; i < LlmAi.FrameDelay; i++) Run(g, ai, 1);
            Assert.IsNull(ai.LastMove, "nothing before the fight");
            while (g.Phase != MatchPhase.Fighting) Run(g, ai, 1);
            Run(g, ai, 1);
            Assert.AreEqual(0, ai.Questions);
            CollectionAssert.Contains(LlmActions.AgentActions, ai.LastMove, "first move of the round is random");
            // The answer is played once the random move is over (it can be long), so give it time.
            for (int i = 0; i < 120 && ai.LastMove != "STAND_A"; i++) Run(g, ai, 1);
            Assert.GreaterOrEqual(ai.Questions, 1);
            Assert.AreEqual("STAND_A", ai.LastMove);
            StringAssert.StartsWith(LlmPrompt.FirstLine, model.Prompts[0]);
        }

        /// <summary>M-AI-3: "STAND_A, STAND_A" performs two jabs: the second waits for the first to end (and a release).</summary>
        [Test]
        public void Agent_MultiMoveAnswer_PlaysEveryMove()
        {
            bool asked = false;
            var (g, ai, model) = Setup(p =>
            {
                if (asked) return new TaskCompletionSource<string>().Task;   // later questions never return
                asked = true;
                return Task.FromResult("- STAND_A\n- STAND_A");
            });
            while (ai.Questions == 0) Run(g, ai, 1);
            int starts = 0;
            for (int i = 0; i < 120; i++)
            {
                var f = g.State.Fighters[0];
                bool wasStart = f.Action == FighterAction.Attack && f.MoveFrame == 1;
                Run(g, ai, 1);
                f = g.State.Fighters[0];
                if (f.Action == FighterAction.Attack && f.MoveFrame == 1 && !wasStart) starts++;
            }
            Assert.AreEqual(2, starts, "both moves of the answer came out");
        }

        [Test]
        public void Agent_NoInputWhileWaiting_OneQuestionAtATime()
        {
            var answer = new TaskCompletionSource<string>();
            var (g, ai, model) = Setup(p => answer.Task);
            while (g.Phase != MatchPhase.Fighting) Run(g, ai, 1);
            Run(g, ai, 60);
            Assert.AreEqual(1, model.Prompts.Count);
            Assert.IsTrue(ai.Waiting);
            var inputs = new List<ushort>();
            Run(g, ai, 30, inputs);
            Assert.That(inputs, Is.All.EqualTo((ushort)0));
            Assert.AreEqual(1, model.Prompts.Count);
            answer.SetResult("- CROUCH_B\n- STAND_B");
            model.Reply = p => new TaskCompletionSource<string>().Task;   // the next question never returns
            Run(g, ai, 1, inputs);
            Assert.AreEqual("CROUCH_B", ai.LastMove);
            Assert.AreNotEqual(0, inputs[inputs.Count - 1]);
            Run(g, ai, 60);
            Assert.AreEqual("STAND_B", ai.LastMove, "the queued move is played before asking again");
            Assert.AreEqual(2, model.Prompts.Count);
        }

        [Test]
        public void Agent_Failure_ChatPlaysRandom_LocalPlaysNothing()
        {
            var (g, ai, _) = Setup(p => Task.FromException<string>(new InvalidOperationException("down")));
            while (g.Phase != MatchPhase.Fighting) Run(g, ai, 1);
            Run(g, ai, 60);
            Assert.Greater(ai.Failures, 0);
            Assert.AreEqual("down", ai.LastError);
            CollectionAssert.Contains(LlmActions.AgentActions, ai.LastMove);

            var (g2, ai2, model2) = Setup(p => Task.FromException<string>(new InvalidOperationException("down")), local: true);
            while (g2.Phase != MatchPhase.Fighting) Run(g2, ai2, 1);
            Run(g2, ai2, 60);
            Assert.Greater(ai2.Failures, 0);
            Assert.IsNull(ai2.LastMove);
            StringAssert.StartsWith("Instruction:", model2.Prompts[0]);
        }

        [Test]
        public void Agent_PlaysAWholeMatch()
        {
            var (g, ai, _) = Setup(p => Task.FromResult("- STAND_D_DF_FA"));
            var cpu = AiRegistry.Create("CPU");
            cpu.Reset(1, 1);
            int guard = 0;
            while (!g.IsFinished && guard++ < 30000) g.Step(ai.Decide(g.State), cpu.Decide(g.State));
            Assert.IsTrue(g.IsFinished);
            Assert.Greater(ai.Questions, 10);
        }
    }
}
