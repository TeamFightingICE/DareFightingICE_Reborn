// ReplayData.cs
// A complete recording of one match - header + run length encoded input data
// Checksum convention stored for frame f is the state checksum after the step that consumed frame f's inputs 

using System;
using System.Collections.Generic;

namespace DFIR.Core.Replay
{
    public sealed class ReplayData
    {
        public const int ChecksumInterval = 60; 

        readonly ReplayHeader header;
        readonly InputRun[] runs; 
        readonly int[] runStarts;
        readonly int[] checkFrames;
        readonly uint[] checkValues; 


        public ReplayData(ReplayHeader header, IReadOnlyList<InputRun> runs, int[] checkpointFrames, uint[] checkpointChecksums)
        {
            if (header == null) throw new ArgumentNullException(nameof(header));
            if (runs == null) throw new ArgumentNullException(nameof(runs));
            checkpointFrames = checkpointFrames ?? Array.Empty<int>();
            checkpointChecksums = checkpointChecksums ?? Array.Empty<uint>();
            if (checkpointFrames.Length != checkpointChecksums.Length)
                throw new ArgumentException("Checkpoint frames and checksums must have the same length.");
            this.runs = new InputRun[runs.Count];
            runStarts = new int[runs.Count];
            long total = 0; 
            for (int i = 0; i < runs.Count; i++)
            {
                if (runs[i].Count <= 0) throw new ArgumentException("Input runs must have a positive count.");
                this.runs[i] = runs[i];
                runStarts[i] = (int)total;
                total += runs[i].Count;
                if (total > int.MaxValue) throw new ArgumentException("Total input run length exceeds maximum allowed value.");
            }
            if (total != header.FrameCount) throw new ArgumentException("Total input run length does not match header frame count.");

            for (int i = 0; i < checkpointFrames.Length; i++)
            {
                int f = checkpointFrames[i];
                if (f < 0 || f >= total) throw new ArgumentException($"Checkpoint frame {f} is out of range.");
                if (i > 0 && f <= checkpointFrames[i - 1]) throw new ArgumentException($"Checkpoint frame {f} is not strictly greater than the previous checkpoint frame.");
            }
            this.header = header.Clone();
            checkFrames = (int[])checkpointFrames.Clone();
            checkValues = (uint[])checkpointChecksums.Clone();
        }

        public ReplayHeader Header => header.Clone();

        public int FrameCount => header.FrameCount;
        public string SimVersion => header.SimVersion;

        public byte[] SettingsBytes => (byte[])header.SettingsBytes.Clone();

        public IReadOnlyList<InputRun> Runs => runs;
        public int CheckpointCount => checkFrames.Length;
        public int GetCheckpointFrame(int index) => checkFrames[index];
        public uint GetCheckpointChecksum(int index) => checkValues[index];

        public void GetInput(int frame, out ushort p1, out ushort p2)
        {
            if (frame < 0 || frame >= header.FrameCount) throw new ArgumentOutOfRangeException(nameof(frame), $"Frame {frame} is out of range.");
            int lo = 0,  hi = runStarts.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) >> 1;
                if (runStarts[mid] <= frame) lo = mid; else hi = mid - 1;
            }
            p1 = runs[lo].P1;
            p2 = runs[lo].P2;
        }

        public bool TryGetChecksum(int frame, out uint checksum)
        {
            int i = Array.BinarySearch(checkFrames, frame);
            if (i >= 0) { checksum = checkValues[i]; return true; }
            checksum = 0;
            return false;
        }

        public void GetAllInputs(out ushort[] p1, out ushort[] p2) => InputRLE.Decode(runs, out p1, out p2);
    }
}