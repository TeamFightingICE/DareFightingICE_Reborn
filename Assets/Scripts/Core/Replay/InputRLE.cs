// InputRLE.cs
// Handles run-length encoding for input sequences

using System;
using System.Collections.Generic;

namespace DFIR.Core.Replay
{
    public readonly struct InputRun : IEquatable<InputRun>
    {
        public readonly ushort P1;
        public readonly ushort P2;
        public readonly int Count;

        public InputRun(ushort p1, ushort p2, int count)
        {
            if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count), "Count must be positive.");
            P1 = p1; P2 = p2; Count = count;
        }

        public bool Equals(InputRun other) => P1 == other.P1 && P2 == other.P2 && Count == other.Count;

        public override bool Equals(object obj) => obj is InputRun other && Equals(other);

        public override int GetHashCode() => (P1 | (P2 << 16) ^ (Count * 31));
        public override string ToString() => $"(({P1}, {P2})x{Count})";
    }

    public static class InputRLE
    {
        public static InputRun[] Encode(ushort[] p1, ushort[] p2)
        {
            if (p1 == null || p2 == null) throw new ArgumentNullException(p1 == null ? nameof(p1) : nameof(p2));
            if (p1.Length != p2.Length) throw new ArgumentException("Input arrays must have the same length.");

            var runs = new List<InputRun>();
            int i = 0;
            while (i < p1.Length)
            {
                int start = i;
                ushort a = p1[i], b = p2[i];
                while (i < p1.Length && p1[i] == a && p2[i] == b) i++;
                runs.Add(new InputRun(a, b, i - start));

            }
            return runs.ToArray();
        }

        public static void Decode(InputRun[] runs, out ushort[] p1, out ushort[] p2)
        {
            if (runs == null) throw new ArgumentNullException(nameof(runs));

            int totalLength = 0;
            for (int r = 0; r < runs.Length; r++) totalLength += runs[r].Count;
            if (totalLength > ReplayCodec.MaxFrames) throw new ArgumentException(nameof(runs), "Total length exceeds maximum allowed frames.");
            p1 = new ushort[totalLength];
            p2 = new ushort[totalLength];
            int f = 0;
            for (int r = 0; r < runs.Length; r++)
            {
                var run = runs[r];
                for (int k = 0; k < run.Count; k++, f++) { p1[f] = run.P1; p2[f] = run.P2; }
            }
        }
    }
}