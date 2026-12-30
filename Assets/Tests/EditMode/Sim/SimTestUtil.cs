// SimTestUtil.cs
// Shared helpers for the simulation tests: input shorthands, a seeded
// deterministic input generator and small "drive the game" routines.

using DFIR.Core;
using DFIR.Core.Sim;

namespace DFIR.Tests
{
    static class SimTestUtil
    {
        public const ushort None = 0;
        public const ushort Up = (ushort)InputBits.Up;
        public const ushort Down = (ushort)InputBits.Down;
        public const ushort Left = (ushort)InputBits.Left;
        public const ushort Right = (ushort)InputBits.Right;
        public const ushort P = (ushort)InputBits.Punch;
        public const ushort K = (ushort)InputBits.Kick;
        public const ushort S = (ushort)InputBits.Super;
        public const ushort Parry = (ushort)InputBits.Parry;

        public const int Px = SimConstants.SubPixelsPerPixel;

        public static FightGame NewGame(int startHealth = 0, int seed = 1, int startMeter = 0, int character = Characters.Zen)
        {
            return FightGame.Create(new MatchSettings(seed, character, character, startHealth, startMeter));
        }

        public static MoveDef Move(FightGame g, int player, int moveId) =>
            Characters.Get(g.State.Fighters[player].CharacterId).GetMove(moveId);

        public static Fighter P1(FightGame g) => g.State.Fighters[0];
        public static Fighter P2(FightGame g) => g.State.Fighters[1];

        public static int Distance(FightGame g) => P2(g).X - P1(g).X;

        /// <summary>Steps with no input until the current phase is Fighting.</summary>
        public static void SkipToFighting(FightGame g)
        {
            int guard = 0;
            while (g.State.Phase != MatchPhase.Fighting && !g.IsFinished && guard++ < 100000) g.Step(0, 0);
        }

        public static void Run(FightGame g, int frames, ushort p1 = 0, ushort p2 = 0)
        {
            for (int i = 0; i < frames; i++) g.Step(p1, p2);
        }

        /// <summary>P1 walks right (P2 idle) until the center distance is &lt;= px pixels.</summary>
        public static void WalkP1Until(FightGame g, int px)
        {
            int guard = 0;
            while (Distance(g) > px * Px && guard++ < 1000) g.Step(Right, 0);
            g.Step(0, 0); // stop walking
        }

        /// <summary>Steps with no input until the predicate holds (or the limit).</summary>
        public static bool RunUntil(FightGame g, System.Func<FightGame, bool> done, int limit = 2000, ushort p1 = 0, ushort p2 = 0)
        {
            for (int i = 0; i < limit; i++)
            {
                if (done(g)) return true;
                g.Step(p1, p2);
            }
            return done(g);
        }

        /// <summary>Seeded LCG input generator: held directions that change every few frames, random button taps.</summary>
        public sealed class RandomInputs
        {
            uint seed;
            ushort held;
            int holdLeft;

            public RandomInputs(uint seed) { this.seed = seed; }

            uint Next()
            {
                seed = seed * 1664525u + 1013904223u;
                return seed >> 8;
            }

            readonly ushort[] macro = new ushort[8];
            int macroLen, macroPos;

            public ushort NextInput()
            {
                if (macroPos < macroLen) return macro[macroPos++];
                if (Next() % 90 == 0)
                {
                    // Scripted special motion so projectiles / rising specials actually happen.
                    ushort f = (Next() & 1) == 0 ? Right : Left;
                    ushort p = (Next() & 1) == 0 ? P : K;
                    if ((Next() & 1) == 0)
                    {
                        macro[0] = Down; macro[1] = (ushort)(Down | f); macro[2] = (ushort)(f | p); macroLen = 3;
                    }
                    else
                    {
                        macro[0] = f; macro[1] = Down; macro[2] = (ushort)(Down | f | p); macroLen = 3;
                    }
                    macroPos = 1;
                    return macro[0];
                }
                if (holdLeft <= 0)
                {
                    uint r = Next() % 9;
                    switch (r)
                    {
                        case 0: held = 0; break;
                        case 1: held = Left; break;
                        case 2: held = Right; break;
                        case 3: held = Down; break;
                        case 4: held = (ushort)(Down | Left); break;
                        case 5: held = (ushort)(Down | Right); break;
                        case 6: held = Up; break;
                        case 7: held = (ushort)(Up | Right); break;
                        default: held = (ushort)(Up | Left); break;
                    }
                    holdLeft = 1 + (int)(Next() % 12);
                }
                holdLeft--;
                ushort input = held;
                if (Next() % 6 == 0) input |= (ushort)(P << (int)(Next() % 4));
                if (Next() % 40 == 0) input |= (ushort)(P | K);
                return input;
            }
        }
    }
}
