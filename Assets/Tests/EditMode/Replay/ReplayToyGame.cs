// ReplayToyGame.cs
// Tiny deterministic IRollbackGame used by the replay tests. `rule` changes the step
// function so a replay recorded with one rule desyncs when played with another.

using System;
using DFIR.Core;

namespace DFIR.Tests
{
    public sealed class ReplayToyGame : IRollbackGame
    {
        int frame;
        int a, b;
        uint acc;
        readonly int rule;
        readonly int length;

        public ReplayToyGame(int rule = 0, int length = int.MaxValue) { this.rule = rule; this.length = length; }

        /// <summary>Factory for ReplayPlayer: settings byte 0 = rule.</summary>
        public static IRollbackGame FromSettings(byte[] settings) => new ReplayToyGame(settings.Length > 0 ? settings[0] : 0);

        public int Frame => frame;
        public bool IsFinished => frame >= length;

        public void Step(ushort p1, ushort p2)
        {
            a += (p1 & 0xF) - 7;
            b += (p2 & 0xF) - 7;
            acc = acc * 31u + p1 * 7u + p2 + (uint)frame;
            if (rule != 0 && frame == 500) acc ^= (uint)rule; // diverges only from frame 500
            frame++;
        }

        public byte[] SaveState()
        {
            var s = new byte[16];
            BitConverter.GetBytes(frame).CopyTo(s, 0);
            BitConverter.GetBytes(a).CopyTo(s, 4);
            BitConverter.GetBytes(b).CopyTo(s, 8);
            BitConverter.GetBytes(acc).CopyTo(s, 12);
            return s;
        }

        public void LoadState(byte[] s)
        {
            frame = BitConverter.ToInt32(s, 0);
            a = BitConverter.ToInt32(s, 4);
            b = BitConverter.ToInt32(s, 8);
            acc = BitConverter.ToUInt32(s, 12);
        }

        public uint Checksum() => StateHash.Fnv1a(SaveState());
    }
}
