// ISession.cs 


using System;
using DFIR.Core;

namespace DFIR.Netcode
{
    public enum SessionStatus
    {
        Synchronizing = 0,
        Running = 1,
        Interrupted = 2,
        Disconnected = 3,
        Desynced = 4,
        Finished = 5,
    }

    public readonly struct ConfirmedFrame
    {
        public readonly int Frame;
        public readonly ushort P1;
        public readonly ushort P2;
        public readonly uint ChecksumAfter;

        public ConfirmedFrame(int frame, ushort p1, ushort p2, uint checksumAfter)
        {
            Frame = frame;
            P1 = p1;
            P2 = p2;
            ChecksumAfter = checksumAfter;
        }
        public override string ToString() => $"#{Frame} p1={P1:X4} p2={P2:X4} cs={ChecksumAfter:X8}";
    }

    public delegate void FrameConfirmedHandler(int frame, ushort p1Input, ushort p2Input, uint checksumAfter);

    public struct SessionStats
    {
        public int PingMs;
        public int KbpsSent;
        public int SendQueue;
        public int RecvQueue;
        public int LocalFramesBehind;
        public int RemoteFramesBehind;
        public int RollbackCount;
        public int LastRollbackFrames;
        public int RecommendedWaitFrames;
    }

    public interface ISession : IDisposable
    {
        IRollbackGame Game { get; }
        int Frame { get; }
        SessionStatus Status { get; }
        int ConfirmedFrameCount { get; }
        ConfirmedFrame LastConfirmed { get; }

        bool AdvanceFrame(ushort localP1Input, ushort localP2Input);

        void Poll();
        SessionStats Stats { get; }
        event FrameConfirmedHandler FrameConfirmed;
        event Action<SessionStatus> StatusChanged;
    }
}