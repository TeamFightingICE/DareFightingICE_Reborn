// SimFingerprint.cs
// What simulation that a particular replay uses

using System;
using System.Collections.Generic;
using DFIR.Core.Replay;

namespace DFIR.Core.Sim
{
    public static class SimFingerprint
    {
        public const int Revision = 1;

        static volatile string value;
        static readonly object gate = new object();

        public static string Value
        {
            get
            {
                if (value != null) return value;
                lock (gate) return value ??= Compute();
            }
        }

        public static bool CanPlay(ReplayHeader header) => header != null && Matches(header.SimVersion);

        public static bool Matches(string recorded)
        {
            if (string.IsNullOrEmpty(recorded)) return false;
            string current = Value;
            if (string.Equals(recorded, current, StringComparison.Ordinal)) return true;
            return false;
        }

        public static string Compute()
        {
            uint h = 2166136261u;
            void Mix(uint x)
            {
                for (int i = 0; i < 4; i++) { h ^= (x >> (i * 8)) & 0xFF; h *= 16777619u; }
            }
            Mix((uint)Revision);
            Mix((uint)Characters.Count);

            for (int c = 0; c < Characters.Count; c++)
            {
                var def = Characters.Get(c);
                for (int o = 0; o < Characters.Count; o++)
                {
                    for (int move = 0; move < def.MoveCount; move++)
                    {
                        ushort[] script = MoveDemo.Build(def, move);
                        if (script.Length == 0) continue;
                        var g = FightGame.Create(new MatchSettings(7, c, o, 0, SimConstants.MaxMeter));
                        int guard = 0;
                        while (g.State.Phase != MatchPhase.Fighting && guard++ < 1000) g.Step(0, 0);
                        for (int f = 0; f < script.Length; f++)
                        {
                            g.Step(script[f], 0);
                            if ((f & 7) == 7) Mix(g.Checksum());
                        }
                        Mix(g.Checksum());
                    }
                }
            }

            for (int a = 0; a < Characters.Count; a++)
                for (int b = 0; b < Characters.Count; b++)
                    for (int meter = 0; meter < 2; meter++)
                        Brawl(a, b, meter != 0, BrawlFrames, Mix);
            return "S" + Revision + "-" + h.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);

        }

        public const int BrawlFrames = 2400;

        public static FightGame Brawl(int a, int b, bool meter, int frames, Action<uint> sample = null, Action<ushort, ushort> inputs = null)
        {
            int m = meter ? 1 : 0;
            var g = FightGame.Create(new MatchSettings(11 + a * 4 + b, a, b, 0, meter ? SimConstants.MaxMeter : 0));
            var p1 = new Brawler(0, (uint)(1 + a * 97 + b * 13 + m * 7));
            var p2 = new Brawler(1, (uint)(5 + b * 89 + a * 31 + m * 3));
            for (int f = 0; f < frames && !g.IsFinished; f++)
            {
                ushort x = p1.Next(g.State), y = p2.Next(g.State);
                inputs?.Invoke(x, y);
                g.Step(x, y);
                if (sample != null && (f & 15) == 15) sample(g.Checksum());
            }
            sample?.Invoke(g.Checksum());
            return g;

        }

        sealed class Brawler
        {
            readonly int me;
            uint rng;
            readonly Queue<ushort> queue = new Queue<ushort>();

            public Brawler(int me, uint seed) { this.me = me; rng = seed == 0 ? 1u : seed; }

            uint Rand(uint n)
            {
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                return rng % n;
            }

            public ushort Next(GameState s)
            {
                if (queue.Count == 0) Plan(s);
                return queue.Dequeue();
            }

            void Hold(ushort bits, int frames) { for (int i = 0; i < frames; i++) queue.Enqueue(bits); }

            void Plan(GameState s)
            {
                bool right = s.Fighters[1 - me].X >= s.Fighters[me].X;
                ushort forward = (ushort)(right ? InputBits.Right : InputBits.Left);
                ushort back = (ushort)(right ? InputBits.Left : InputBits.Right);
                const ushort up = (ushort)InputBits.Up, down = (ushort)InputBits.Down;
                const ushort P = (ushort)InputBits.Punch, K = (ushort)InputBits.Kick, S = (ushort)InputBits.Super, Pa = (ushort)InputBits.Parry;
                ushort button = Rand(2) == 0 ? P : K;
                switch (Rand(16))
                {
                    case 0: case 1: case 2: Hold(forward, 4 + (int)Rand(30)); break;
                    case 3: Hold(back, 4 + (int)Rand(12)); break;
                    case 4: Hold((ushort)(down | back), 6 + (int)Rand(20)); break;
                    // standing normal
                    case 5: Hold(button, 1); Hold(0, 2 + (int)Rand(10)); break;
                    // crouching normal
                    case 6: Hold((ushort)(down | button), 1); Hold(down, 2 + (int)Rand(8)); break;
                    // forward normal
                    case 7: Hold((ushort)(forward | button), 1); Hold(0, 3 + (int)Rand(8)); break;
                    // jump-in
                    case 8:
                        Hold((ushort)(up | (Rand(2) == 0 ? forward : 0)), 1); Hold(0, 8 + (int)Rand(8));
                        Hold(button, 1); Hold(0, 20); break;
                    // QCF
                    case 9: Hold(down, 2); Hold((ushort)(down | forward), 2); Hold((ushort)(forward | button), 1); Hold(0, 10); break;
                    // DP
                    case 10: Hold(forward, 2); Hold(down, 2); Hold((ushort)(down | forward | button), 1); Hold(0, 10); break;
                    // QCB
                    case 11: Hold(down, 2); Hold((ushort)(down | back), 2); Hold((ushort)(back | button), 1); Hold(0, 10); break;
                    // super
                    case 12: Hold(down, 2); Hold((ushort)(down | forward), 2); Hold((ushort)(forward | S), 1); Hold(0, 20); break;
                    // throw
                    case 13: Hold(forward, 10 + (int)Rand(30)); Hold((ushort)(back | P), 1); Hold(0, 6); break;
                    // parry 
                    case 14: Hold((ushort)(Rand(2) == 0 ? Pa : (down | Pa)), 1); Hold(0, 4 + (int)Rand(10)); break;
                    default: Hold((ushort)(P | K), 1); Hold(0, 1 + (int)Rand(4)); break;
                }
            }
        }

    }
}
