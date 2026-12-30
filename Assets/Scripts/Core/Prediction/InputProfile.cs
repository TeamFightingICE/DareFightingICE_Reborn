// InputProfile.cs
// Defines the input profile for a player, including their preferred inputs and strategies.
// This can be used to customize AI behavior or player input handling based on the profile.

using System;
using System.Collections.Generic;
using System.IO;

namespace DFIR.Core.Prediction
{
    public sealed class InputProfile
    {
        public static int Levels => LevelsFor(Situation.Scheme);
        static int LevelsFor(int scheme) => Situation.HasOpponent(scheme) ? MaxLevels : 5;
        public const int MaxLevels = 7;
        public const int NoSymbol = 256;
        public const int MaxRun = 80;
        // DRPF
        const int FileMagic = 0x46505244;
        const int FileVersion = 3;

        public sealed class Node
        {
            public int Total;
            public int Count;
            public ushort[] Symbols = new ushort[4];
            public int[] Counts = new int[4];

            public int CountOf(int symbol)
            {
                for (int i = 0; i < Count; i++) if (Symbols[i] == symbol) return Counts[i];
                return 0;
            }

            internal void Add(int symbol, int n)
            {
                Total += n;
                for (int i = 0; i < Count; i++)
                {
                    if (Symbols[i] == symbol)
                    {
                        Counts[i] += n;
                        return;
                    }
                }
                if (Count == Symbols.Length)
                {
                    Array.Resize(ref Symbols, Symbols.Length * 2);
                    Array.Resize(ref Counts, Counts.Length * 2);
                }
                Symbols[Count] = (ushort)symbol;
                Counts[Count] = n;
                Count++;
            }
        }

        readonly Dictionary<ulong, Node> nodes = new Dictionary<ulong, Node>();

        public string Label = "";

        public int SituationScheme { get; private set; } = Situation.Scheme;

        public long Frames { get; private set; }

        public int Streams { get; private set; }

        public int NodeCount => nodes.Count;

        public static int Symbol(ushort input)
        {
            const ushort simBits = (ushort)(InputBits.Up | InputBits.Down | InputBits.Left | InputBits.Right | InputBits.Punch | InputBits.Kick | InputBits.Super | InputBits.Parry);
            return InputUtil.SOCDClean((ushort)(input & simBits));
        }

        // Run length as a context exactly up to 32 frames then 33-48, 49-64, 65+
        public static int RunBucket(int run)
        {
            if (run <= 32) return run < 0 ? 0 : run;
            if (run <= 48) return 33;
            if (run <= 64) return 34;
            return 35;
        }

        static ulong Key(int level, int situation, int prev, int cur, int runBucket)
        {
            int opponent = level >= 5 ? (situation & Situation.OpponentMask) >> Situation.OpponentShift : 0;
            situation = Situation.OwnContext(situation);
            switch (level)
            {
                case 6: case 4: break;
                case 3: situation = 0; break;
                case 5: case 2: prev = 0; break;
                case 1: prev = 0; situation = 0; break;
                default: prev = 0; situation = 0; runBucket = 0; break;
            }
            return ((ulong)(opponent & 0x3) << 40) | ((ulong)(level & 0x7) << 31) | ((ulong)(situation & 0x7F) << 24) | ((ulong)(prev & 0x1FF) << 15)
            | ((ulong)(cur & 0x1FF) << 6) | ((ulong)(runBucket & 0x3F));
        }

        public Node Get(int level, int situation, int prev, int cur, int run)
        {
            nodes.TryGetValue(Key(level, situation, prev, cur, RunBucket(run)), out var n);
            return n;
        }

        public void Add(int situation, int prev, int cur, int run, int next)
        {
            int rb = RunBucket(run);
            for (int level = 0, levels = LevelsFor(SituationScheme); level < levels; level++)
            {
                ulong key = Key(level, situation, prev, cur, rb);
                if (!nodes.TryGetValue(key, out var n)) nodes[key] = n = new Node();
                n.Add(next, 1);
            }
            Frames++;
        }

        public void AddStream(ushort[] inputs, byte[] situations, int length)
        {
            if (Situation.HasOpponent(SituationScheme))
                throw new ArgumentException("Scheme 3 situation codes do not fin in a byte (opponent information included); pass ushort situations", nameof(situations));
            var wide = new ushort[length];
            for (int i = 0; i < length; i++) wide[i] = situations[i];
            AddStream(inputs, wide, length);
        }

        public void AddStream(ushort[] inputs, ushort[] situations, int length)
        {
            if (length < 2) return;
            int prev = NoSymbol, cur = Situation.Relative(Symbol(inputs[0]), situations[0]), run = 1;
            for (int i = 1; i < length; i++)
            {
                int next = Situation.Relative(Symbol(inputs[i]), situations[i]);
                Add(situations[i], prev, cur, run, next);
                Advance(ref prev, ref cur, ref run, next);
            }
            Streams++;
        }

        public static void Advance(ref int prev, ref int cur, ref int run, int next)
        {
            if (next == cur) { if (run < MaxRun) run++; }
            else { prev = cur; cur = next; run = 1; }
        }

        public void Merge(InputProfile other)
        {
            if (other.SituationScheme != SituationScheme && other.Frames > 0)
                throw new InvalidOperationException("Cannot merge input profiles with different situation schemes.");
            foreach (var kv in other.nodes)
            {
                if (!nodes.TryGetValue(kv.Key, out var n)) nodes[kv.Key] = n = new Node();
                var o = kv.Value;
                for (int i = 0; i < o.Count; i++) n.Add(o.Symbols[i], o.Counts[i]);
            }
            Frames += other.Frames;
            Streams += other.Streams;
        }

        // file formatting
        public byte[] ToBytes()
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms))
            {
                w.Write(FileMagic);
                w.Write(FileVersion);
                w.Write(Label ?? "");
                w.Write(SituationScheme);
                w.Write(Frames);
                w.Write(Streams);
                var keys = new List<ulong>(nodes.Keys);
                keys.Sort();
                w.Write(keys.Count);
                foreach (ulong k in keys)
                {
                    var n = nodes[k];
                    w.Write(k);
                    w.Write(n.Count);
                    for (int i = 0; i < n.Count; i++)
                    {
                        w.Write(n.Symbols[i]);
                        w.Write(n.Counts[i]);
                    }
                }
            }
            return ms.ToArray();
        }

        public static InputProfile FromBytes(byte[] data)
        {
            using var r = new BinaryReader(new MemoryStream(data));
            if (r.ReadUInt32() != FileMagic) throw new InvalidDataException("Not an input profile file.");
            if (r.ReadUInt32() != FileVersion) throw new InvalidDataException("Unsupported input profile file version.");
            var p = new InputProfile { Label = r.ReadString() };
            p.SituationScheme = r.ReadInt32();
            p.Frames = r.ReadInt64();
            p.Streams = r.ReadInt32();
            int keyCount = r.ReadInt32();
            if (keyCount < 0) throw new InvalidDataException("Invalid key count.");
            for (int j = 0; j < keyCount; j++)
            {
                ulong k = r.ReadUInt64();
                var n = new Node();
                int count = r.ReadInt32();
                if (count < 0 || count > NoSymbol) throw new InvalidDataException("Invalid node count.");
                long total = 0;
                for (int i = 0; i < count; i++)
                {
                    ushort s = r.ReadUInt16();
                    int hits = r.ReadInt32();
                    total += hits;
                    if (s >= NoSymbol || hits <= 0 || total > int.MaxValue) throw new InvalidDataException("Invalid node data.");
                    n.Add(s, hits);
                }
                p.nodes[k] = n;
            }
            if (r.BaseStream.Position != data.Length) throw new InvalidDataException("Extra data at the end of the input profile file.");
            return p;
        }
    }
}