// ReplayRecorder.cs
// Collects confirmed frames from a session
// Produces a ReplayData at the end of a match. Frames must arrive strictly in order starting at 0

using System;
using System.Collections.Generic;

namespace DFIR.Core.Replay
{
    public sealed class ReplayRecorder
    {
        ReplayHeader header;
        readonly List<InputRun> runs = new List<InputRun>();
        readonly List<int> checkFrames = new List<int>();
        readonly List<uint> checkValues = new List<uint>();
        ushort runP1, runP2;
        int runCount;
        int nextFrame;
        uint lastChecksum;

        public bool IsRecording { get; private set; }

        public int FrameCount => nextFrame;

        // Starts recording a new replay session with the specified parameters
        public void Begin(string simVersion, byte[] settingBytes, long createdUtcTicks, string p1Name, string p2Name, string gameVersion = null)
        {
            header = new ReplayHeader
            {
                SimVersion = simVersion ?? "",
                GameVersion = gameVersion ?? simVersion ?? "",
                SettingsBytes = settingBytes == null ? Array.Empty<byte>() : (byte[])settingBytes.Clone(),
                CreatedUtcTicks = createdUtcTicks,
                P1Name = p1Name ?? "",
                P2Name = p2Name ?? ""
            };
            runs.Clear(); checkFrames.Clear(); checkValues.Clear();
            runCount = 0; nextFrame = 0; lastChecksum = 0;
            IsRecording = true;
        }

        public void RecordFrame(int frame, ushort p1, ushort p2, uint checksumAfter)
        {
            if (!IsRecording) throw new InvalidOperationException("ReplayRecorder called before Begin() or after Finish()");
            if (frame != nextFrame) throw new InvalidOperationException("Frames must be recorded in order starting from 0");
            if (runCount > 0 && p1 == runP1 && p2 == runP2) runCount++;
            else
            {
                FlushRun();
                runP1 = p1; runP2 = p2; runCount = 1;
            }
            if (frame % ReplayData.ChecksumInterval == 0)
            {
                checkFrames.Add(frame);
                checkValues.Add(checksumAfter);
            }
            lastChecksum = checksumAfter;
            nextFrame++;
        }

        public ReplayData Finish(byte result, string summary)
        {
            if (!IsRecording) throw new InvalidOperationException("ReplayRecorder called before Begin() or after Finish()");
            FlushRun();
            if (nextFrame > 0 && checkFrames[checkFrames.Count - 1] != nextFrame - 1)
            {
                checkFrames.Add(nextFrame - 1);
                checkValues.Add(lastChecksum);
            }
            header.FrameCount = nextFrame;
            header.Result = result;
            header.Summary = summary ?? "";
            IsRecording = false;
            return new ReplayData(header, runs.ToArray(), checkFrames.ToArray(), checkValues.ToArray());
        }

        void FlushRun()
        {
            if (runCount > 0) runs.Add(new InputRun(runP1, runP2, runCount));
            runCount = 0;
        }
    }
}