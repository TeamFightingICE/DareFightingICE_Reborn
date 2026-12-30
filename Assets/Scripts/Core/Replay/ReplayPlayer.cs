// ReplayPlayer.cs
// Plays a ReplayData back through a fresh game instance
// Stepping applies the recorded inputs and verifies checksum checkpoints

using System;
using System.Collections.Generic;

namespace DFIR.Core.Replay
{
    public sealed class ReplayPlayer
    {
        public const int KeyFrameInterval = 120;

        readonly ReplayData data;
        readonly List<byte[]> keyFrames = new List<byte[]>();

        public IRollbackGame Game { get; }

        public int Frame { get; private set; }

        public int FrameCount => data.FrameCount;

        public bool IsAtEnd => Frame >= data.FrameCount;

        public ReplayData Data => data;

        public bool DesyncDetected => FirstDesyncFrame >= 0;

        public int FirstDesyncFrame { get; private set; } = -1; 

        public ReplayPlayer(ReplayData data, Func<byte[], IRollbackGame> createGame)
        {
            this.data = data ?? throw new ArgumentNullException(nameof(data));
            if (createGame == null) throw new ArgumentNullException(nameof(createGame));
            Game = createGame(data.SettingsBytes);
            if (Game == null) throw new InvalidOperationException("Failed to create game instance.");
            keyFrames.Add(Game.SaveState());
        }

        public ReplayPlayer(ReplayData data, Func<byte[], IRollbackGame> createGame, string requiredSimVersion)
            : this(CheckVersion(data, requiredSimVersion), createGame) { }
    
        static ReplayData CheckVersion(ReplayData data, string simVersion)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (!string.Equals(data.SimVersion, simVersion, StringComparison.Ordinal))
                throw new InvalidOperationException($"Replay data sim version '{data.SimVersion}' does not match required sim version '{simVersion}'.");
            return data;
        }

        public void GetInput(int frame, out ushort p1, out ushort p2) => data.GetInput(frame, out p1, out p2);

        public bool StepForward()
        {
            if (IsAtEnd) return false;
            int f = Frame;
            data.GetInput(f, out ushort p1, out ushort p2);
            Game.Step(p1, p2);
            Frame = f + 1;

            if (data.TryGetChecksum(f, out uint expected) && Game.Checksum() != expected)
            {
                if (FirstDesyncFrame < 0 || f < FirstDesyncFrame) FirstDesyncFrame = f;
            }
            if (Frame % KeyFrameInterval == 0 && Frame / KeyFrameInterval == keyFrames.Count)
                keyFrames.Add(Game.SaveState());
            return true;
        }

        public void SeekTo(int target)
        {
            if (target < 0) target = 0;
            if (target > data.FrameCount) target = data.FrameCount;
            if (target == Frame) return;

            int k = Math.Min(target / KeyFrameInterval, keyFrames.Count - 1);
            int keyFrame = k * KeyFrameInterval;
            if (target < Frame || keyFrame > Frame)
            {
                Game.LoadState(keyFrames[k]);
                Frame = keyFrame;
            }
            while (Frame < target) StepForward();
        }

        public void Restart() => SeekTo(0);
        public int KeyFrameCount => keyFrames.Count;

    }
}