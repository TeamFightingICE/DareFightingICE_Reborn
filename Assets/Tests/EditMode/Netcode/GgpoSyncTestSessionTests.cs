// GgpoSyncTestSessionTests.cs
// GGPO's own sync test (save, load, re-simulate, compare every frame) over the real FightGame
// for a whole 3-round match, plus a deliberately broken game to prove desyncs are reported
// instead of hitting GGPO's DebugBreak().

using System;
using DFIR.Core;
using DFIR.Netcode;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class GgpoSyncTestSessionTests
    {
        [TestCase(1, 11)]
        [TestCase(7, 23)]
        public void FullMatchHasNoDesync(int checkDistance, int seed)
        {
            int buffersBefore = GgpoSessionBase.OutstandingNativeBuffers;
            using (new NetcodeTestUtil.TempWorkingDirectory())
            {
                var game = NetcodeTestUtil.NewMatch(seed);
                var session = GgpoSyncTestSession.Create(game, checkDistance);
                var log = new NetcodeTestUtil.ConfirmedLog(session);
                var p1 = new SimTestUtil.RandomInputs((uint)seed);
                var p2 = new SimTestUtil.RandomInputs((uint)seed * 77u + 5);
                try
                {
                    int guard = 0;
                    while (session.Status != SessionStatus.Finished)
                    {
                        Assert.IsTrue(guard++ < 20000, "match did not finish");
                        session.Poll();
                        session.AdvanceFrame(p1.NextInput(), p2.NextInput());
                        Assert.AreNotEqual(SessionStatus.Desynced, session.Status, "desync at frame " + session.FirstDesyncFrame);
                    }
                    Assert.AreEqual(-1, session.FirstDesyncFrame);
                    Assert.IsTrue(session.VerifiedFrames > 1000, "GGPO should have re-simulated most frames");
                    Assert.IsTrue(session.RollbackCount > 0);
                    Assert.IsTrue(game.IsFinished);
                    Assert.Less(game.Frame - log.Frames.Count, checkDistance, "confirmations lag by at most checkDistance frames");
                    NetcodeTestUtil.AssertMatchesOffline(log.Frames, game.Settings);
                }
                finally
                {
                    session.Dispose();
                }
            }
            Assert.AreEqual(buffersBefore, GgpoSessionBase.OutstandingNativeBuffers, "leaked native state buffers");
        }

        [Test]
        public void NonDeterministicGameIsReportedAsDesync()
        {
            using (new NetcodeTestUtil.TempWorkingDirectory())
            {
                var session = GgpoSyncTestSession.Create(new LeakyGame(), 3);
                SessionStatus? raised = null;
                session.StatusChanged += s => raised = s;
                try
                {
                    for (int i = 0; i < 20 && session.Status != SessionStatus.Desynced; i++)
                    {
                        session.Poll();
                        session.AdvanceFrame(0, 0);
                    }
                    Assert.AreEqual(SessionStatus.Desynced, session.Status);
                    Assert.AreEqual(SessionStatus.Desynced, raised);
                    Assert.IsTrue(session.FirstDesyncFrame >= 0);
                    Assert.IsFalse(session.AdvanceFrame(0, 0), "Desynced is terminal");
                }
                finally
                {
                    session.Dispose();
                }
            }
        }

        /// <summary>M-NET-2: a desync in the match's final frame must surface as Desynced, not be hidden by Finished.</summary>
        [Test]
        public void DesyncInTheLastFrameIsNotHiddenByFinished()
        {
            using (new NetcodeTestUtil.TempWorkingDirectory())
            {
                var session = GgpoSyncTestSession.Create(new DesyncsOnLastFrameGame(), 8);
                try
                {
                    for (int i = 0; i < 40 && session.Status != SessionStatus.Desynced && session.Status != SessionStatus.Finished; i++)
                    {
                        session.Poll();
                        session.AdvanceFrame(0, 0);
                    }
                    Assert.AreEqual(SessionStatus.Desynced, session.Status);
                    Assert.AreEqual(DesyncsOnLastFrameGame.LastFrame, session.FirstDesyncFrame);
                }
                finally
                {
                    session.Dispose();
                }
            }
        }

        /// <summary>
        /// A Step that throws while GGPO re-simulates must fault the session with a managed exception. GGPO ignores
        /// advance_frame's result, so skipping ggpo_advance_frame would hit its ASSERT (MessageBox + exit) or DebugBreak.
        /// </summary>
        [Test]
        public void StepThatThrowsDuringResimulation_FaultsTheSession_AndTheProcessSurvives()
        {
            int buffersBefore = GgpoSessionBase.OutstandingNativeBuffers;
            using (new NetcodeTestUtil.TempWorkingDirectory())
            {
                var game = new ThrowsAfterRollbackGame();
                var session = GgpoSyncTestSession.Create(game, 3);
                try
                {
                    var e = Assert.Throws<InvalidOperationException>(() =>
                    {
                        for (int i = 0; i < 20; i++)
                        {
                            session.Poll();
                            session.AdvanceFrame(0, 0);
                        }
                    });
                    StringAssert.Contains("re-simulation step", e.InnerException?.Message ?? e.Message);
                    Assert.IsTrue(game.Loaded, "the failure happened during a re-simulation");
                    Assert.Throws<InvalidOperationException>(() => session.AdvanceFrame(0, 0), "faulted is final");
                }
                finally
                {
                    session.Dispose();
                }
            }
            Assert.AreEqual(buffersBefore, GgpoSessionBase.OutstandingNativeBuffers, "leaked native state buffers");
        }

        [Test]
        public void InvalidArgumentsThrow()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => GgpoSyncTestSession.Create(NetcodeTestUtil.NewMatch(), 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => GgpoSyncTestSession.Create(NetcodeTestUtil.NewMatch(), 9));
            Assert.Throws<ArgumentNullException>(() => GgpoSyncTestSession.Create(null, 2));
            var g = NetcodeTestUtil.NewMatch();
            g.Step(0, 0);
            Assert.Throws<ArgumentException>(() => GgpoSyncTestSession.Create(g, 2));
        }

        /// <summary>Steps normally until the first LoadState (GGPO's first rollback), then every Step throws.</summary>
        sealed class ThrowsAfterRollbackGame : IRollbackGame
        {
            int frame;
            public bool Loaded;

            public int Frame => frame;
            public bool IsFinished => false;

            public void Step(ushort p1, ushort p2)
            {
                if (Loaded) throw new InvalidOperationException("re-simulation step failed");
                frame++;
            }

            public byte[] SaveState() => BitConverter.GetBytes(frame);

            public void LoadState(byte[] s)
            {
                frame = BitConverter.ToInt32(s, 0);
                Loaded = true;
            }

            public uint Checksum() => StateHash.Fnv1a(SaveState());
        }

        /// <summary>Finishes after frame LastFrame, and only that step diverges on re-simulation.</summary>
        sealed class DesyncsOnLastFrameGame : IRollbackGame
        {
            public const int LastFrame = 9;
            int frame, value, lastSteps;

            public int Frame => frame;
            public bool IsFinished => frame > LastFrame;

            public void Step(ushort p1, ushort p2)
            {
                if (frame == LastFrame) value += ++lastSteps;
                frame++;
            }

            public byte[] SaveState()
            {
                var b = new byte[8];
                BitConverter.GetBytes(frame).CopyTo(b, 0);
                BitConverter.GetBytes(value).CopyTo(b, 4);
                return b;
            }

            public void LoadState(byte[] s)
            {
                frame = BitConverter.ToInt32(s, 0);
                value = BitConverter.ToInt32(s, 4);
            }

            public uint Checksum() => StateHash.Fnv1a(SaveState());
        }

        /// <summary>Its Step depends on a counter that SaveState/LoadState ignore, so re-simulation diverges.</summary>
        sealed class LeakyGame : IRollbackGame
        {
            int frame, value, hidden;

            public int Frame => frame;
            public bool IsFinished => false;

            public void Step(ushort p1, ushort p2)
            {
                hidden++;
                value += hidden;
                frame++;
            }

            public byte[] SaveState()
            {
                var b = new byte[8];
                BitConverter.GetBytes(frame).CopyTo(b, 0);
                BitConverter.GetBytes(value).CopyTo(b, 4);
                return b;
            }

            public void LoadState(byte[] s)
            {
                frame = BitConverter.ToInt32(s, 0);
                value = BitConverter.ToInt32(s, 4);
            }

            public uint Checksum() => StateHash.Fnv1a(SaveState());
        }
    }
}
