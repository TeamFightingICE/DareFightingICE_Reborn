// RlTests.cs
// The RL AI's building blocks: the network's analytic gradient against finite differences (the PPO trainer relies on
// it), save / load, the action mask, the observation size, and full matches with an untrained network (no crash,
// reproducible). If a trained policy is present in Assets/Resources/AI it must beat RANDOM.

using System;
using System.IO;
using DFIR.Core;
using DFIR.Core.AI;
using DFIR.Core.AI.Rl;
using DFIR.Core.Sim;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class RlTests
    {
        static RlNetwork SmallNet(int seed)
        {
            var n = new RlNetwork(7, 5, 4);
            n.InitRandom(seed);
            // Bigger policy weights than the default init so the policy isn't uniform.
            var r = new Random(seed + 1);
            for (int i = 0; i < n.Params.Length; i++) n.Params[i] += (float)(r.NextDouble() - 0.5) * 0.6f;
            return n;
        }

        static float Loss(RlNetwork n, float[] x, bool[] mask, int action, float oldLogp, float adv, float target, float ent)
        {
            var s = new RlNetwork.Scratch(n);
            n.Forward(x, mask, s);
            var g = new float[n.ParameterCount];
            return n.Backward(x, mask, action, oldLogp, adv, target, 0.2f, 0.5f, ent, s, g, new float[n.Hidden], new float[n.Hidden]);
        }

        [TestCase(0.3f, 0f)]      // ratio inside the clip range: policy gradient active
        [TestCase(-0.8f, 0.05f)]  // negative advantage, with entropy
        public void Gradient_MatchesFiniteDifferences(float adv, float entropyCoef)
        {
            var n = SmallNet(3);
            var x = new float[] { 0.5f, -1f, 0.25f, 0.8f, -0.3f, 0f, 1f };
            var mask = new[] { true, false, true, true };
            int action = 2;
            var s = new RlNetwork.Scratch(n);
            n.Forward(x, mask, s);
            float oldLogp = (float)Math.Log(s.Probs[action]) - 0.05f;   // ratio ~1.05: unclipped
            var grad = new float[n.ParameterCount];
            n.Backward(x, mask, action, oldLogp, adv, 0.7f, 0.2f, 0.5f, entropyCoef, s, grad, new float[n.Hidden], new float[n.Hidden]);

            int checkedCount = 0;
            for (int i = 0; i < n.ParameterCount; i += 3)
            {
                float keep = n.Params[i];
                const float h = 1e-3f;
                n.Params[i] = keep + h;
                float up = Loss(n, x, mask, action, oldLogp, adv, 0.7f, entropyCoef);
                n.Params[i] = keep - h;
                float down = Loss(n, x, mask, action, oldLogp, adv, 0.7f, entropyCoef);
                n.Params[i] = keep;
                float numeric = (up - down) / (2 * h);
                Assert.AreEqual(numeric, grad[i], 2e-3 + 0.02 * Math.Abs(numeric), "parameter " + i);
                checkedCount++;
            }
            Assert.Greater(checkedCount, 20);
        }

        [Test]
        public void MaskedActions_GetNoProbability()
        {
            var n = SmallNet(5);
            var s = new RlNetwork.Scratch(n);
            n.Forward(new float[7], new[] { false, true, false, true }, s);
            Assert.AreEqual(0f, s.Probs[0]);
            Assert.AreEqual(0f, s.Probs[2]);
            Assert.AreEqual(1f, s.Probs[1] + s.Probs[3], 1e-5);
        }

        [Test]
        public void SaveLoad_RoundTrips()
        {
            var n = RlNetwork.Create(16);
            n.InitRandom(9);
            n.Info = "test";
            n.ObservationDelay = 12;
            var m = RlNetwork.Load(n.Save());
            CollectionAssert.AreEqual(n.Params, m.Params);
            Assert.AreEqual("test", m.Info);
            Assert.AreEqual(12, m.ObservationDelay);
            Assert.IsTrue(m.MatchesGame);
            Assert.Throws<InvalidDataException>(() => RlNetwork.Load(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));

            n.Params[3] = float.NaN;
            Assert.Throws<InvalidDataException>(() => RlNetwork.Load(n.Save()), "NaN weights are rejected");
            Assert.IsFalse(RlPolicy.TryLoadDefault(n.Save(), out _));
        }

        [Test]
        public void Mask_FollowsTheRules()
        {
            var g = FightGame.Create(new MatchSettings(1));
            SimTestUtil.SkipToFighting(g);
            var mask = new bool[RlActions.Count];
            var f = g.State.Fighters[0];
            RlActions.Mask(f, false, mask);
            Assert.IsTrue(mask[RlActions.Wait]);
            Assert.IsFalse(mask[Array.IndexOf(RlActions.All, DfiActions.Super)], "no meter, no super");
            Assert.IsTrue(mask[Array.FindIndex(RlActions.All, a => a.Name == "STAND_A")]);
            Assert.IsFalse(mask[Array.FindIndex(RlActions.All, a => a.Name == "AIR_A")], "air actions on the ground");
            f.Action = FighterAction.Blockstun;
            Assert.AreEqual(3, RlActions.Mask(f, false, mask), "only guards (and WAIT) in blockstun");
        }

        [Test]
        public void Observation_HasTheDeclaredSize_AndIsFinite()
        {
            var g = FightGame.Create(new MatchSettings(1, Characters.Lud, Characters.Garnet));
            var agent = new RlAgent();
            agent.Reset(1);
            int decisions = 0;
            for (int i = 0; i < 600; i++)
            {
                if (agent.Tick(g.State))
                {
                    decisions++;
                    Assert.AreEqual(RlFeatures.Size, agent.Observation.Length);
                    foreach (float v in agent.Observation) Assert.IsFalse(float.IsNaN(v) || float.IsInfinity(v));
                    g.Step(0, agent.Apply(RlActions.Wait));
                }
                else g.Step(0, agent.Continue());
            }
            Assert.Greater(decisions, 10);
        }

        static FightGame Play(IFighterAI p1, IFighterAI p2, int seed, int c1, int c2, System.Collections.Generic.List<uint> checksums = null)
        {
            var g = FightGame.Create(new MatchSettings(seed, c1, c2, 150));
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
        public void UntrainedNetwork_PlaysFullMatches_Reproducibly()
        {
            var n = RlNetwork.Create(32);
            n.InitRandom(4);
            var first = new System.Collections.Generic.List<uint>();
            var second = new System.Collections.Generic.List<uint>();
            var ai = new RlAi(n);
            Play(ai, new RandomAi(), 3, Characters.Nez, Characters.Zen, first);
            Assert.Greater(ai.Decisions, 50);
            Play(new RlAi(n), new RandomAi(), 3, Characters.Nez, Characters.Zen, second);
            CollectionAssert.AreEqual(first, second);
        }

        [Test]
        public void SetDefault_RegistersRl()
        {
            var keep = RlPolicy.Default;
            var n = RlNetwork.Create(8);
            n.InitRandom(1);
            try
            {
                Assert.IsTrue(RlPolicy.TryLoadDefault(n.Save(), out _));
                Assert.IsTrue(AiRegistry.Contains("RL"));
                Assert.AreEqual("RL", AiRegistry.Create("rl").Name);
                Assert.IsFalse(RlPolicy.TryLoadDefault(new byte[3], out string error));
                Assert.IsNotNull(error);
            }
            finally
            {
                // Don't leave a random network registered as "RL" for the other tests.
                if (keep != null) RlPolicy.SetDefault(keep);
                else AiRegistry.Unregister("RL");
            }
        }

        static string TrainedPolicyPath()
        {
            var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "Assets"))) dir = dir.Parent;
            return dir == null ? null : Path.Combine(dir.FullName, "Assets", "Resources", "AI", "rl_policy.bytes");
        }

        [Test]
        public void TrainedPolicy_BeatsRandom()
        {
            string path = TrainedPolicyPath();
            if (path == null || !File.Exists(path)) Assert.Ignore("no trained policy (run Tools/RlTrainer)");
            var n = RlNetwork.Load(File.ReadAllBytes(path));
            if (!n.MatchesGame) Assert.Inconclusive("the trained policy is out of date: retrain it");
            int won = 0, lost = 0;
            for (int c = 0; c < Characters.Count; c++)
            {
                var g = Play(new RlAi(n), new RandomAi(), 10 + c, c, (c + 1) % Characters.Count);
                won += g.State.RoundWins[0];
                lost += g.State.RoundWins[1];
            }
            Assert.Greater(won, lost * 3, $"RL {won} rounds, RANDOM {lost}");
        }
    }
}
