// GgpoSyncTestSession.cs

using System;
using DFIR.Core;

namespace DFIR.Netcode
{
    public sealed class GgpoSyncTestSession : GgpoSessionBase
    {
        const int SavedRingSize = 64;
        readonly int[] savedFrames = new int[SavedRingSize];
        readonly uint[] savedChecksums = new uint[SavedRingSize];
        int p1Handle, p2Handle;
        int verifiedThrough = -1;

        GgpoSyncTestSession(IRollbackGame game, int checkDistance) : base(game)
        {
            CheckDistance = checkDistance;
            for (int i = 0; i < SavedRingSize; i++) savedFrames[i] = -1;
        }

        public int CheckDistance { get; }

        public int FirstDesyncFrame { get; private set; } = -1;

        public int VerifiedFrames { get; private set; }

        public static GgpoSyncTestSession Create(IRollbackGame game, int checkDistance = 2)
        {
            if (checkDistance < 1 || checkDistance > GgpoNative.GGPO_MAX_PREDICTION_FRAMES)
                throw new ArgumentOutOfRangeException(nameof(checkDistance), "1..8");
            var s = new GgpoSyncTestSession(game, checkDistance);
            try
            {
                s.Start();
                return s;
            }
            catch
            {
                s.Dispose();
                throw;
            }
        }

        void Start()
        {
            var cb = Callbacks;
            var prev = EnterNative();
            try
            {
                CheckStart(GgpoNative.ggpo_start_synctest(out handle, ref cb, GameName, NumPlayers, InputSize, CheckDistance), "ggpo_start_synctest");
                var p1 = GGPOPlayer.Local(1);
                var p2 = GGPOPlayer.Local(2);

                CheckStart(GgpoNative.ggpo_add_player(handle, ref p1, out p1Handle), "ggpo_add_player p1");
                CheckStart(GgpoNative.ggpo_add_player(handle, ref p2, out p2Handle), "ggpo_add_player p2");
            }
            finally
            {
                ExitNative(prev);
            }
            AfterNative();
        }

        public override bool AdvanceFrame(ushort localP1Input, ushort localP2Input)
        {
            ThrowIfUnusable();
            if (handle == IntPtr.Zero) return false;
            if (Status == SessionStatus.Synchronizing)
            {
                Idle();
                if (Status == SessionStatus.Synchronizing) return false;
            }
            if (Status == SessionStatus.Desynced || Status == SessionStatus.Disconnected) return false;

            if (AddLocalInput(p1Handle, Sanitize(localP1Input)) != GGPOErrorCode.GGPO_OK) return false;
            if (AddLocalInput(p2Handle, Sanitize(localP2Input)) != GGPOErrorCode.GGPO_OK) return false;

            SyncStepAdvance();
            if (Status != SessionStatus.Desynced) ConfirmThrough(verifiedThrough);
            return true;
        }

        protected override uint OnStateSaved(int frame, uint checksum)
        {
            int slot = frame & (SavedRingSize - 1);
            if (!InResimulation)
            {
                savedFrames[slot] = frame;
                savedChecksums[slot] = checksum;
                return checksum;
            }

            if (savedFrames[slot] != frame) return checksum;
            VerifiedFrames++;
            uint original = savedChecksums[slot];
            if (original != checksum)
            {
                if (FirstDesyncFrame < 0) FirstDesyncFrame = frame - 1;
                SetStatus(SessionStatus.Desynced);
                return original;
            }
            if (frame - 1 > verifiedThrough) verifiedThrough = frame - 1;
            return checksum;
        }
    }
}