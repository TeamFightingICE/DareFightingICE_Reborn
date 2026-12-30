// RandomAi.cs
// Baseline opponent ("RANDOM"): holds random directions for random lengths and taps random
// buttons. Seeded, so a series is reproducible. Useful as a floor for research AIs.

using DFIR.Core.Sim;

namespace DFIR.Core.AI
{
    public sealed class RandomAi : IFighterAI
    {
        static readonly ushort[] Directions =
        {
            0,
            (ushort)InputBits.Left, (ushort)InputBits.Right,
            (ushort)InputBits.Down, (ushort)(InputBits.Down | InputBits.Left), (ushort)(InputBits.Down | InputBits.Right),
            (ushort)InputBits.Up, (ushort)(InputBits.Up | InputBits.Left), (ushort)(InputBits.Up | InputBits.Right),
        };

        static readonly ushort[] Buttons =
        {
            (ushort)InputBits.Punch, (ushort)InputBits.Kick, (ushort)InputBits.Super, (ushort)InputBits.Parry,
            (ushort)(InputBits.Punch | InputBits.Kick),
        };

        uint rng;
        ushort direction;
        int holdFrames;
        bool released = true;

        public string Name => "RANDOM";

        public void Reset(int playerIndex, int seed)
        {
            lastFrame = -1;
            rng = (uint)seed * 747796405u + 2891336453u + (uint)playerIndex * 104729u;
            if (rng == 0) rng = 1;
            direction = 0;
            holdFrames = 0;
            released = true;
        }

        uint Next()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return rng;
        }

        int lastFrame = -1;
        ushort lastOutput;

        public ushort Decide(GameState state)
        {
            if (state.Frame == lastFrame) return lastOutput;   // asked twice for one frame (GGPO stall): don't advance queues / rng
            lastFrame = state.Frame;
            return lastOutput = DecideFrame(state);
        }

        ushort DecideFrame(GameState state)
        {
            if (state.Phase != MatchPhase.Fighting) return 0;

            if (holdFrames-- <= 0)
            {
                direction = Directions[Next() % (uint)Directions.Length];
                holdFrames = 4 + (int)(Next() % 30u);
            }

            ushort input = direction;
            if (released && Next() % 6u == 0)
            {
                input |= Buttons[Next() % (uint)Buttons.Length];
                released = false;
            }
            else released = true;
            return input;
        }
    }
}
