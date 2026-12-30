// RlAi.cs
// "RL": plays with a network trained by self-play (Tools/RlTrainer, PPO). One network plays every character and
// matchup (both characters are part of its observation). It samples its action from the policy with a seeded
// random number generator, so the same seed gives the same match.
//
// RlPolicy holds the default network. The host loads the weights and calls RlPolicy.SetDefault, which registers
// "RL" in AiRegistry: the game from Resources/AI/rl_policy.bytes (Game/RlPolicyLoader.cs), the tools from a file.

using System;
using DFIR.Core.Sim;

namespace DFIR.Core.AI.Rl
{
    public sealed class RlAi : IFighterAI
    {
        readonly RlNetwork net;
        readonly RlNetwork.Scratch scratch;
        readonly RlAgent agent;
        readonly bool greedy;
        uint rng = 1;
        int lastFrame = -1;
        ushort lastOutput;

        /// <summary>Decisions taken (diagnostics).</summary>
        public int Decisions { get; private set; }

        public RlAi(RlNetwork network, string name = "RL", bool greedy = false)
        {
            net = network ?? throw new ArgumentNullException(nameof(network));
            if (!net.MatchesGame) throw new ArgumentException("the RL policy was trained for different features / actions; retrain it");
            scratch = new RlNetwork.Scratch(net);
            agent = new RlAgent(net.ObservationDelay, net.HoldFrames);
            Name = name;
            this.greedy = greedy;
        }

        public string Name { get; }

        public void Reset(int playerIndex, int seed)
        {
            agent.Reset(playerIndex, seed);
            rng = (uint)seed * 2654435761u + 0x68E31DA4u + (uint)playerIndex * 1013u;
            if (rng == 0) rng = 1;
            lastFrame = -1;
            lastOutput = 0;
            Decisions = 0;
        }

        public ushort Decide(GameState state)
        {
            if (state.Frame == lastFrame) return lastOutput;
            lastFrame = state.Frame;
            if (!agent.Tick(state)) return lastOutput = agent.Continue();
            net.Forward(agent.Observation, agent.Mask, scratch);
            Decisions++;
            return lastOutput = agent.Apply(greedy ? Argmax(scratch.Probs) : Sample(scratch.Probs, NextFloat()));
        }

        float NextFloat()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return (rng >> 8) * (1f / 16777216f);
        }

        public static int Sample(float[] probs, float u)
        {
            float acc = 0;
            int last = -1;
            for (int a = 0; a < probs.Length; a++)
            {
                if (probs[a] <= 0) continue;
                last = a;
                acc += probs[a];
                if (u < acc) return a;
            }
            return last < 0 ? RlActions.Wait : last;
        }

        public static int Argmax(float[] probs)
        {
            int best = RlActions.Wait;
            for (int a = 0; a < probs.Length; a++) if (probs[a] > probs[best]) best = a;
            return best;
        }
    }

    public static class RlPolicy
    {
        static RlNetwork current;

        /// <summary>The loaded default network, or null.</summary>
        public static RlNetwork Default => current;

        /// <summary>Sets the default network and registers "RL" (replacing an older one).</summary>
        public static void SetDefault(RlNetwork network)
        {
            current = network ?? throw new ArgumentNullException(nameof(network));
            AiRegistry.Register("RL", () => new RlAi(current));
        }

        /// <summary>Loads a policy file and makes it the default; false (and nothing registered) if it can't be used.</summary>
        public static bool TryLoadDefault(byte[] data, out string error)
        {
            error = null;
            try
            {
                var n = RlNetwork.Load(data);
                if (!n.MatchesGame) { error = "RL policy shape doesn't match this game version (retrain it)"; return false; }
                SetDefault(n);
                return true;
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
        }
    }
}
