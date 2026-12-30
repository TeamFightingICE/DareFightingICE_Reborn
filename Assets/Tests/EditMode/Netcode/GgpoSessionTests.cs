// GgpoSessionTests.cs
// GGPO P2P sessions over the real FightGame: local versus, two in-process netplay peers on
// localhost (direct and through a lossy, latent, reordering relay), replay recording from
// FrameConfirmed, and disposal / native buffer hygiene.

using System;
using DFIR.Core;
using DFIR.Core.Replay;
using DFIR.Core.Sim;
using DFIR.Netcode;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class GgpoSessionTests
    {
        static GgpoSession RunLocalMatch(FightGame game, int seed, NetcodeTestUtil.ConfirmedLog[] logOut, Action<GgpoSession> beforeRun = null)
        {
            var session = GgpoSession.CreateLocal(game);
            logOut[0] = new NetcodeTestUtil.ConfirmedLog(session);
            beforeRun?.Invoke(session);
            try
            {
                var p1 = new SimTestUtil.RandomInputs((uint)seed);
                var p2 = new SimTestUtil.RandomInputs((uint)seed * 31u + 3);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                double runningAt = -1;
                while (session.Status != SessionStatus.Finished)
                {
                    Assert.IsTrue(sw.Elapsed.TotalSeconds < 120, "local match did not finish; status " + session.Status + " frame " + session.Frame);
                    session.Poll();
                    if (runningAt < 0 && session.Status != SessionStatus.Synchronizing) runningAt = sw.Elapsed.TotalSeconds;
                    session.AdvanceFrame(p1.NextInput(), p2.NextInput());
                    Assert.AreNotEqual(SessionStatus.Disconnected, session.Status);
                }
                Assert.IsTrue(runningAt < 0.4, "local handshake should not need GGPO's 500 ms retry (took " + runningAt + " s)");
            }
            catch
            {
                session.Dispose();
                throw;
            }
            return session;
        }

        [Test]
        public void LocalVersusFullMatch()
        {
            int buffersBefore = GgpoSessionBase.OutstandingNativeBuffers;
            var game = NetcodeTestUtil.NewMatch(3);
            var logs = new NetcodeTestUtil.ConfirmedLog[1];
            var statuses = new System.Collections.Generic.List<SessionStatus>();
            var session = RunLocalMatch(game, 1234, logs, s => s.StatusChanged += statuses.Add);
            try
            {
                Assert.IsTrue(session.IsLocalVersus);
                Assert.IsTrue(game.IsFinished);
                Assert.AreEqual(SessionStatus.Running, statuses[0]);
                Assert.AreEqual(SessionStatus.Finished, statuses[statuses.Count - 1]);
                var frames = logs[0].Frames;
                Assert.AreEqual(frames[frames.Count - 1].Frame + 1, session.ConfirmedFrameCount);
                Assert.AreEqual(frames[frames.Count - 1].ChecksumAfter, session.LastConfirmed.ChecksumAfter);
                NetcodeTestUtil.AssertMatchesOffline(frames, game.Settings);
                // Exactly 3 rounds were played.
                for (int r = 0; r < SimConstants.RoundsPerMatch; r++) Assert.AreNotEqual(Outcome.None, game.RoundWinner(r));
            }
            finally
            {
                session.Dispose();
            }
            Assert.AreEqual(buffersBefore, GgpoSessionBase.OutstandingNativeBuffers, "leaked native state buffers");
        }

        [Test]
        public void TwoPeersOverLocalhostAgreeOnEveryFrame()
        {
            RunPeers(useRelay: false, seed: 5, startHealth: 0, timeoutSeconds: 180);
        }

        [Test]
        public void TwoPeersThroughLossyRelayRollBackAndAgree()
        {
            // 30-120 ms latency, 10% loss, reordering: rollbacks must happen and both peers must
            // still confirm identical frames. Low start health keeps the match short in real time.
            var result = RunPeers(useRelay: true, seed: 9, startHealth: 600, timeoutSeconds: 240);
            Assert.IsTrue(result.RollbacksA + result.RollbacksB > 0, "expected rollbacks through the lossy relay");
            Assert.IsTrue(result.RollbacksA > 0 && result.RollbacksB > 0, "both peers should have rolled back");
        }

        struct PeerResult
        {
            public int RollbacksA, RollbacksB;
        }

        static PeerResult RunPeers(bool useRelay, int seed, int startHealth, double timeoutSeconds)
        {
            int buffersBefore = GgpoSessionBase.OutstandingNativeBuffers;
            int portA = NetUtil.FindFreeUdpPort();
            int portB = NetUtil.FindFreeUdpPort(portA);
            var relay = useRelay ? new NetcodeTestUtil.UdpRelay(portA, portB, seed) : null;
            var gameA = NetcodeTestUtil.NewMatch(seed, startHealth);
            var gameB = NetcodeTestUtil.NewMatch(seed, startHealth);
            GgpoSession a = null, b = null;
            try
            {
                // Through the relay the handshake alone can take seconds (GGPO retries lost sync
                // packets every 2 s), so allow a longer silence before calling it a disconnect.
                int timeout = useRelay ? 10000 : 3000;
                a = GgpoSession.CreateNetplay(gameA, 0, portA, "127.0.0.1", useRelay ? relay.PortForA : portB, frameDelay: 2, disconnectTimeoutMs: timeout);
                b = GgpoSession.CreateNetplay(gameB, 1, portB, "127.0.0.1", useRelay ? relay.PortForB : portA, frameDelay: 2, disconnectTimeoutMs: timeout);
                Assert.AreEqual(0, a.LocalPlayerIndex);
                Assert.AreEqual(1, b.LocalPlayerIndex);
                var logA = new NetcodeTestUtil.ConfirmedLog(a);
                var logB = new NetcodeTestUtil.ConfirmedLog(b);

                NetcodeTestUtil.PumpUntilFinished(a, b, relay, seed, timeoutSeconds);

                NetcodeTestUtil.AssertSameStream(logA.Frames, logB.Frames);
                NetcodeTestUtil.AssertMatchesOffline(logA.Frames, gameA.Settings);
                var stats = a.Stats;
                Assert.IsTrue(stats.RollbackCount >= 0);
                if (useRelay)
                {
                    Assert.IsTrue(relay.Dropped > 0, "relay should have dropped packets");
                    Assert.IsTrue(relay.Reordered > 0, "relay should have reordered packets");
                }
                return new PeerResult { RollbacksA = a.RollbackCount, RollbacksB = b.RollbackCount };
            }
            finally
            {
                a?.Dispose();
                b?.Dispose();
                relay?.Dispose();
                Assert.AreEqual(buffersBefore, GgpoSessionBase.OutstandingNativeBuffers, "leaked native state buffers");
            }
        }

        [Test]
        public void PeerVanishingBeforeItsFirstInputIsADisconnectNotACrash()
        {
            // Upstream GGPO would call LoadFrame(-1) and abort the process here (see GgpoSession
            // "DISCONNECT GUARD"); the session must report Disconnected instead.
            int buffersBefore = GgpoSessionBase.OutstandingNativeBuffers;
            int portA = NetUtil.FindFreeUdpPort();
            int portB = NetUtil.FindFreeUdpPort(portA);
            var a = GgpoSession.CreateNetplay(NetcodeTestUtil.NewMatch(), 0, portA, "127.0.0.1", portB, 2, disconnectTimeoutMs: 600, disconnectNotifyStartMs: 200);
            var b = GgpoSession.CreateNetplay(NetcodeTestUtil.NewMatch(), 1, portB, "127.0.0.1", portA, 2, disconnectTimeoutMs: 600, disconnectNotifyStartMs: 200);
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while ((a.Status != SessionStatus.Running || b.Status != SessionStatus.Running) && sw.Elapsed.TotalSeconds < 10)
                {
                    a.Poll();
                    b.Poll();
                }
                Assert.AreEqual(SessionStatus.Running, a.Status);
                b.Dispose(); // B vanishes without ever sending an input

                sw.Restart();
                while (a.Status != SessionStatus.Disconnected && sw.Elapsed.TotalSeconds < 10)
                {
                    a.Poll();
                    a.AdvanceFrame(0, 0);
                }
                Assert.AreEqual(SessionStatus.Disconnected, a.Status);
                Assert.IsTrue(a.Frame <= GgpoNative.GGPO_MAX_PREDICTION_FRAMES, "A cannot pass GGPO's prediction barrier alone");
                Assert.AreEqual(0, a.ConfirmedFrameCount);
                Assert.IsFalse(a.AdvanceFrame(0, 0), "Disconnected is terminal");
                for (int i = 0; i < 50; i++) a.Poll(); // still alive, GGPO's own timeout stays parked
            }
            finally
            {
                a.Dispose();
                b.Dispose();
            }
            Assert.AreEqual(buffersBefore, GgpoSessionBase.OutstandingNativeBuffers);
        }

        [Test]
        public void RecordedReplayPlaysBackToTheSameFinalChecksum()
        {
            var game = NetcodeTestUtil.NewMatch(21);
            var recorder = new ReplayRecorder();
            recorder.Begin(FightGame.DFIRVersion, game.Settings.ToBytes(), 638000000000000000L, "P1", "P2");
            var logs = new NetcodeTestUtil.ConfirmedLog[1];
            var session = RunLocalMatch(game, 77, logs, s => s.FrameConfirmed += recorder.RecordFrame);
            uint finalChecksum;
            try
            {
                finalChecksum = session.LastConfirmed.ChecksumAfter;
            }
            finally
            {
                session.Dispose();
            }

            byte result = game.MatchWinner == Outcome.P1 ? ReplayResult.P1 : game.MatchWinner == Outcome.P2 ? ReplayResult.P2 : ReplayResult.Draw;
            var data = recorder.Finish(result, "P1 " + game.RoundWins(0) + " - " + game.RoundWins(1) + " P2");
            data = ReplayCodec.FromBytes(ReplayCodec.ToBytes(data)); // through the file format too
            Assert.AreEqual(logs[0].Frames.Count, data.FrameCount);

            var player = new ReplayPlayer(data, bytes => FightGame.Create(MatchSettings.FromBytes(bytes)), FightGame.DFIRVersion);
            while (player.StepForward()) { }
            Assert.IsTrue(player.IsAtEnd);
            Assert.IsFalse(player.DesyncDetected, "replay desync at " + player.FirstDesyncFrame);
            Assert.IsTrue(player.Game.IsFinished);
            Assert.AreEqual(finalChecksum, player.Game.Checksum());
        }

        [Test]
        public void DisposeTwiceIsSafeAndStopsTheSession()
        {
            int buffersBefore = GgpoSessionBase.OutstandingNativeBuffers;
            var session = GgpoSession.CreateLocal(NetcodeTestUtil.NewMatch());
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (session.Frame < 200 && sw.Elapsed.TotalSeconds < 10)
            {
                session.Poll();
                session.AdvanceFrame(0, 0);
            }
            Assert.IsTrue(session.Frame > 0, "local session should be running");
            session.Dispose();
            session.Dispose();
            Assert.IsTrue(session.IsDisposed);
            session.Poll(); // no-op after dispose
            Assert.Throws<ObjectDisposedException>(() => session.AdvanceFrame(0, 0));
            Assert.AreEqual(buffersBefore, GgpoSessionBase.OutstandingNativeBuffers, "leaked native state buffers");

            var never = GgpoSession.CreateNetplay(NetcodeTestUtil.NewMatch(), 0, NetUtil.FindFreeUdpPort(), "127.0.0.1", 9, frameDelay: 0);
            never.Poll();
            Assert.IsFalse(never.AdvanceFrame(0, 0), "no peer: still synchronizing");
            Assert.AreEqual(SessionStatus.Synchronizing, never.Status);
            never.Dispose();
            never.Dispose();
            Assert.AreEqual(buffersBefore, GgpoSessionBase.OutstandingNativeBuffers);
        }

        /// <summary>M-NET-6: GGPO never times out a peer that never answers the sync handshake; the session must.</summary>
        [Test]
        public void APeerThatNeverSynchronizesIsADisconnect()
        {
            long now = 0;
            var s = GgpoSession.CreateNetplay(NetcodeTestUtil.NewMatch(), 0, NetUtil.FindFreeUdpPort(), "127.0.0.1", 9, frameDelay: 0, clockMs: () => now);
            try
            {
                s.Poll();
                Assert.AreEqual(SessionStatus.Synchronizing, s.Status);
                now = GgpoSession.SynchronizeTimeoutMs;
                s.Poll();
                Assert.AreEqual(SessionStatus.Disconnected, s.Status);
                Assert.IsFalse(s.AdvanceFrame(0, 0));
            }
            finally
            {
                s.Dispose();
            }
        }

        /// <summary>
        /// Audit 1: hostile packets from the peer's own address (an unknown message type, a runt, an input message
        /// whose sizes lie) used to hit a GGPO ASSERT, which exits the whole process. Now they are dropped.
        /// </summary>
        [Test]
        public void MalformedPacketsFromThePeerAreDropped_NotAnExit()
        {
            using (var peer = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
            {
                int peerPort = ((System.Net.IPEndPoint)peer.Client.LocalEndPoint).Port;
                int localPort = NetUtil.FindFreeUdpPort(peerPort);
                var s = GgpoSession.CreateNetplay(NetcodeTestUtil.NewMatch(), 0, localPort, "127.0.0.1", peerPort, frameDelay: 0);
                try
                {
                    var to = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, localPort);
                    // header: magic (0 before sync, so it passes), sequence, type
                    byte[][] packets =
                    {
                        new byte[] { 0, 0, 1, 0, 200 },                       // unknown type
                        new byte[] { 0 },                                       // runt
                        new byte[] { 0, 0, 2, 0, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                                     0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 255, 255, 255, 1, 2 },   // input, lying sizes
                    };
                    for (int round = 0; round < 3; round++)
                    {
                        foreach (var p in packets) peer.Send(p, p.Length, to);
                        System.Threading.Thread.Sleep(20);
                        s.Poll();   // before the fix the test process exited right here
                    }
                    Assert.AreEqual(SessionStatus.Synchronizing, s.Status, "still alive, still waiting for a real peer");
                }
                finally
                {
                    s.Dispose();
                }
            }
        }

        [Test]
        public void BadArgumentsAndBusyPortsAreRejectedBeforeGgpoSeesThem()
        {
            var g = NetcodeTestUtil.NewMatch();
            Assert.Throws<ArgumentOutOfRangeException>(() => GgpoSession.CreateNetplay(g, 2, 7000, "127.0.0.1", 7001));
            Assert.Throws<ArgumentOutOfRangeException>(() => GgpoSession.CreateNetplay(g, 0, 0, "127.0.0.1", 7001));
            Assert.Throws<ArgumentOutOfRangeException>(() => GgpoSession.CreateNetplay(g, 0, 7000, "127.0.0.1", 7001, frameDelay: 9));
            Assert.Throws<ArgumentException>(() => GgpoSession.CreateNetplay(g, 0, 7000, "0.0.0.0", 7001));
            Assert.Throws<ArgumentException>(() => GgpoSession.CreateNetplay(g, 0, 7000, "", 7001));

            using (var busy = new System.Net.Sockets.UdpClient(0))
            {
                int port = ((System.Net.IPEndPoint)busy.Client.LocalEndPoint).Port;
                Assert.Throws<InvalidOperationException>(() => GgpoSession.CreateNetplay(g, 0, port, "127.0.0.1", 7001));
            }
        }

        [Test]
        public void SanitizeMasksStartAndCleansSocd()
        {
            ushort raw = (ushort)(InputBits.Left | InputBits.Right | InputBits.Start | InputBits.Punch);
            Assert.AreEqual((ushort)InputBits.Punch, GgpoSessionBase.Sanitize(raw));
            Assert.AreEqual((ushort)InputBits.Up, GgpoSessionBase.Sanitize((ushort)(InputBits.Up | InputBits.Down)));
        }
    }
}
