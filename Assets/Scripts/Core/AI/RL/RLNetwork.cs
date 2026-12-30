// RlNetwork.cs
// The RL AI's neural network: a small fully connected actor-critic.
//   input (RlFeatures.Size) -> tanh(Hidden) -> tanh(Hidden) -> { policy logits (RlActions.Count), value (1) }
// Forward pass for playing (allocation-free with a caller-owned Scratch), backward pass for the PPO trainer
// (Tools/RlTrainer) and the gradient-check test, and a small binary file format (Save / Load).
// Plain float math: the AI only produces inputs, so its float results never touch the deterministic integer sim
// (replays and netplay record inputs, not AI decisions).

using System;
using System.IO;
using System.Text;

namespace DFIR.Core.AI.Rl
{
    public sealed class RlNetwork
    {
        const uint Magic = 0x4C524644; // "DFRL"
        const int FileVersion = 1;

        public readonly int Inputs, Hidden, Actions;
        /// <summary>Opponent observation delay (frames) and movement-action hold (frames) the network was trained with.</summary>
        public int ObservationDelay = RlFeatures.DefaultDelay;
        public int HoldFrames = RlAgent.DefaultHoldFrames;
        /// <summary>Free text: game version, iterations, date (written by the trainer).</summary>
        public string Info = "";

        // Parameters, all in one array: W1[H,I] b1[H] W2[H,H] b2[H] Wp[A,H] bp[A] Wv[H] bv[1].
        public readonly float[] Params;
        readonly int w1, b1, w2, b2, wp, bp, wv, bv;

        public RlNetwork(int inputs, int hidden, int actions)
        {
            Inputs = inputs; Hidden = hidden; Actions = actions;
            int o = 0;
            w1 = o; o += hidden * inputs; b1 = o; o += hidden;
            w2 = o; o += hidden * hidden; b2 = o; o += hidden;
            wp = o; o += actions * hidden; bp = o; o += actions;
            wv = o; o += hidden; bv = o; o += 1;
            Params = new float[o];
        }

        public int ParameterCount => Params.Length;

        /// <summary>Default size for this game.</summary>
        public static RlNetwork Create(int hidden = 128) => new RlNetwork(RlFeatures.Size, hidden, RlActions.Count);

        /// <summary>Orthogonal-ish init: scaled uniform; small policy head (near-uniform start), unit value head.</summary>
        public void InitRandom(int seed)
        {
            var r = new Random(seed);
            void Fill(int at, int count, int fanIn, float gain)
            {
                float a = gain * (float)Math.Sqrt(3.0 / fanIn);
                for (int i = 0; i < count; i++) Params[at + i] = (float)(r.NextDouble() * 2 - 1) * a;
            }
            Array.Clear(Params, 0, Params.Length);
            Fill(w1, Hidden * Inputs, Inputs, 1.4f);
            Fill(w2, Hidden * Hidden, Hidden, 1.4f);
            Fill(wp, Actions * Hidden, Hidden, 0.01f);
            Fill(wv, Hidden, Hidden, 1f);
        }

        public RlNetwork Clone()
        {
            var n = new RlNetwork(Inputs, Hidden, Actions) { ObservationDelay = ObservationDelay, HoldFrames = HoldFrames, Info = Info };
            Array.Copy(Params, n.Params, Params.Length);
            return n;
        }

        public void CopyFrom(RlNetwork other) => Array.Copy(other.Params, Params, Params.Length);

        // ------------------------------------------------------------------ forward

        /// <summary>Per-caller buffers (one per thread / AI instance).</summary>
        public sealed class Scratch
        {
            public readonly float[] H1, H2, Logits, Probs;
            public float Value;
            public Scratch(RlNetwork n)
            {
                H1 = new float[n.Hidden]; H2 = new float[n.Hidden];
                Logits = new float[n.Actions]; Probs = new float[n.Actions];
            }
        }

        /// <summary>Forward pass. Masked actions (mask[a] == false) get probability 0.</summary>
        public void Forward(float[] x, bool[] mask, Scratch s)
        {
            var p = Params;
            for (int h = 0; h < Hidden; h++)
            {
                float sum = p[b1 + h];
                int row = w1 + h * Inputs;
                for (int i = 0; i < Inputs; i++) sum += p[row + i] * x[i];
                s.H1[h] = (float)Math.Tanh(sum);
            }
            for (int h = 0; h < Hidden; h++)
            {
                float sum = p[b2 + h];
                int row = w2 + h * Hidden;
                for (int i = 0; i < Hidden; i++) sum += p[row + i] * s.H1[i];
                s.H2[h] = (float)Math.Tanh(sum);
            }
            float max = float.NegativeInfinity;
            for (int a = 0; a < Actions; a++)
            {
                float sum = p[bp + a];
                int row = wp + a * Hidden;
                for (int i = 0; i < Hidden; i++) sum += p[row + i] * s.H2[i];
                s.Logits[a] = sum;
                if (mask[a] && sum > max) max = sum;
            }
            float total = 0;
            for (int a = 0; a < Actions; a++)
            {
                float e = mask[a] ? (float)Math.Exp(s.Logits[a] - max) : 0f;
                s.Probs[a] = e;
                total += e;
            }
            if (total > 0) for (int a = 0; a < Actions; a++) s.Probs[a] /= total;
            float v = p[bv];
            for (int i = 0; i < Hidden; i++) v += p[wv + i] * s.H2[i];
            s.Value = v;
        }

        // ------------------------------------------------------------------ backward (PPO loss)

        /// <summary>
        /// Adds to `grad` the gradient of this sample's loss
        ///   policyLoss = -min(ratio * adv, clip(ratio, 1-eps, 1+eps) * adv),   ratio = p(action) / exp(oldLogProb)
        ///   valueLoss  = valueCoef * (V - target)^2
        ///   entropy    = -entropyCoef * H(p)
        /// Forward must have been run on (x, mask) into s. Returns the loss (for logging).
        /// </summary>
        public float Backward(float[] x, bool[] mask, int action, float oldLogProb, float advantage, float valueTarget,
                              float clipEps, float valueCoef, float entropyCoef, Scratch s, float[] grad, float[] dH2, float[] dH1)
        {
            var p = Params;
            float pa = Math.Max(s.Probs[action], 1e-8f);
            float logp = (float)Math.Log(pa);
            float ratio = (float)Math.Exp(Math.Max(-20f, Math.Min(20f, logp - oldLogProb)));   // no overflow to Inf
            float unclipped = ratio * advantage;
            float clipped = Math.Max(1 - clipEps, Math.Min(1 + clipEps, ratio)) * advantage;
            float policyLoss = -Math.Min(unclipped, clipped);
            // d(policyLoss)/d(logp): -adv*ratio when the unclipped term is the active one, else 0.
            bool active = unclipped <= clipped;
            float dLogp = active ? -advantage * ratio : 0f;

            // Entropy H = -sum p log p; d(-c*H)/dlogit_k = c * p_k * (log p_k + H).
            float entropy = 0;
            for (int a = 0; a < Actions; a++) if (mask[a] && s.Probs[a] > 0) entropy -= s.Probs[a] * (float)Math.Log(s.Probs[a]);

            // dLoss/dlogit_k = dLogp * (onehot_k - p_k) + entropyCoef * p_k * (log p_k + H)
            Array.Clear(dH2, 0, Hidden);
            for (int a = 0; a < Actions; a++)
            {
                if (!mask[a]) continue;
                float pk = s.Probs[a];
                float g = dLogp * ((a == action ? 1f : 0f) - pk);
                if (pk > 0) g += entropyCoef * pk * ((float)Math.Log(pk) + entropy);
                if (g == 0) continue;
                grad[bp + a] += g;
                int row = wp + a * Hidden;
                for (int i = 0; i < Hidden; i++)
                {
                    grad[row + i] += g * s.H2[i];
                    dH2[i] += g * p[row + i];
                }
            }

            float vErr = s.Value - valueTarget;
            float valueLoss = valueCoef * vErr * vErr;
            float dV = 2 * valueCoef * vErr;
            grad[bv] += dV;
            for (int i = 0; i < Hidden; i++)
            {
                grad[wv + i] += dV * s.H2[i];
                dH2[i] += dV * p[wv + i];
            }

            // Through tanh 2.
            Array.Clear(dH1, 0, Hidden);
            for (int h = 0; h < Hidden; h++)
            {
                float d = dH2[h] * (1 - s.H2[h] * s.H2[h]);
                if (d == 0) continue;
                grad[b2 + h] += d;
                int row = w2 + h * Hidden;
                for (int i = 0; i < Hidden; i++)
                {
                    grad[row + i] += d * s.H1[i];
                    dH1[i] += d * p[row + i];
                }
            }
            // Through tanh 1.
            for (int h = 0; h < Hidden; h++)
            {
                float d = dH1[h] * (1 - s.H1[h] * s.H1[h]);
                if (d == 0) continue;
                grad[b1 + h] += d;
                int row = w1 + h * Inputs;
                for (int i = 0; i < Inputs; i++) grad[row + i] += d * x[i];
            }
            return policyLoss + valueLoss - entropyCoef * entropy;
        }

        // ------------------------------------------------------------------ file

        public byte[] Save()
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(Magic); w.Write(FileVersion);
                w.Write(Inputs); w.Write(Hidden); w.Write(Actions);
                w.Write(ObservationDelay); w.Write(HoldFrames);
                byte[] info = Encoding.UTF8.GetBytes(Info ?? "");
                w.Write(info.Length); w.Write(info);
                w.Write(Params.Length);
                foreach (float f in Params) w.Write(f);
                w.Flush();
                return ms.ToArray();
            }
        }

        public static RlNetwork Load(byte[] data)
        {
            using (var r = new BinaryReader(new MemoryStream(data)))
            {
                if (r.ReadUInt32() != Magic) throw new InvalidDataException("not an RL policy file");
                int version = r.ReadInt32();
                if (version != FileVersion) throw new InvalidDataException("unsupported RL policy version " + version);
                int inputs = r.ReadInt32(), hidden = r.ReadInt32(), actions = r.ReadInt32();
                const int maxSize = 4096;   // far above any real policy; keeps the parameter count from overflowing
                if (inputs <= 0 || hidden <= 0 || actions <= 0 || inputs > maxSize || hidden > maxSize || actions > maxSize)
                    throw new InvalidDataException($"bad RL policy shape {inputs}x{hidden}x{actions}");
                var n = new RlNetwork(inputs, hidden, actions) { ObservationDelay = r.ReadInt32(), HoldFrames = r.ReadInt32() };
                int infoLength = r.ReadInt32();
                n.Info = Encoding.UTF8.GetString(r.ReadBytes(infoLength));
                int count = r.ReadInt32();
                if (count != n.Params.Length) throw new InvalidDataException("parameter count mismatch");
                for (int i = 0; i < count; i++)
                {
                    float p = r.ReadSingle();
                    // A diverged training run saves NaN weights: the AI would silently do nothing.
                    if (!float.IsFinite(p)) throw new InvalidDataException("RL policy has a NaN or infinite weight");
                    n.Params[i] = p;
                }
                return n;
            }
        }

        /// <summary>True if this file's shapes match the current game's features and actions.</summary>
        public bool MatchesGame => Inputs == RlFeatures.Size && Actions == RlActions.Count && DFIR.Core.Sim.Characters.Count <= RlFeatures.CharacterSlots;
    }
}
