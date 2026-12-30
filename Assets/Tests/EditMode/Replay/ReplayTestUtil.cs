// ReplayTestUtil.cs
// Shared helpers: deterministic pseudo-random inputs and "play a match and record it".

using DFIR.Core.Replay;

namespace DFIR.Tests
{
    public static class ReplayTestUtil
    {
        /// <summary>Inputs that hold each value for a random 1..20 frames (realistic repetition).</summary>
        public static void MakeInputs(int frames, uint seed, out ushort[] p1, out ushort[] p2)
        {
            p1 = new ushort[frames];
            p2 = new ushort[frames];
            uint s = seed | 1u;
            ushort c1 = 0, c2 = 0;
            int hold1 = 0, hold2 = 0;
            for (int i = 0; i < frames; i++)
            {
                if (hold1 == 0) { s = Next(s); c1 = (ushort)(s & 0x1FF); s = Next(s); hold1 = 1 + (int)(s % 20); }
                if (hold2 == 0) { s = Next(s); c2 = (ushort)(s & 0x1FF); s = Next(s); hold2 = 1 + (int)(s % 20); }
                p1[i] = c1; p2[i] = c2;
                hold1--; hold2--;
            }
        }

        public static uint Next(uint s) { s ^= s << 13; s ^= s >> 17; s ^= s << 5; return s; }

        /// <summary>Runs a ReplayToyGame with the given inputs, recording every frame.</summary>
        public static ReplayData Record(int frames, uint seed, int rule = 0, long ticks = 638000000000000000L, string gameVersion = null)
        {
            MakeInputs(frames, seed, out var p1, out var p2);
            var game = new ReplayToyGame(rule);
            var rec = new ReplayRecorder();
            rec.Begin("toy-1", new byte[] { (byte)rule }, ticks, "Alice", "Bob", gameVersion);
            for (int f = 0; f < frames; f++)
            {
                game.Step(p1[f], p2[f]);
                rec.RecordFrame(f, p1[f], p2[f], game.Checksum());
            }
            return rec.Finish(ReplayResult.P1, "P1 2 - 1 P2");
        }
    }
}
