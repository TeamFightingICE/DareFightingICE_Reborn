// RelayServerTests.cs
// The room / relay server with real UDP on localhost: room codes, refusals, a full GGPO match through
// the relay (with and without simulated lag / loss), a DIRECT room (the server only introduces the
// players), the research logs, and the network profile text format.

using System.Diagnostics;
using System.IO;
using DFIR.Core.Sim;
using DFIR.Netcode;
using DFIR.Netcode.Relay;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class RelayServerTests
    {
        static void PumpUntilSettled(RelayServer server, params RoomClient[] clients)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                server.Poll();
                bool waiting = false;
                foreach (var c in clients)
                {
                    c.Poll();
                    if (c.State == ConnectState.Waiting) waiting = true;
                }
                server.Poll();
                if (!waiting) return;
                Assert.Less(sw.Elapsed.TotalSeconds, 5, "room handshake did not finish");
                System.Threading.Thread.Sleep(1);
            }
        }

        /// <summary>Host creates, joiner joins; both Ready. Returns (host, joiner).</summary>
        static (RoomClient host, RoomClient join) Pair(RelayServer server, RelayRoute route, string profile = "default")
        {
            var host = RoomClient.CreateRoom("127.0.0.1", server.Port, "v1", Characters.Zen, 2, route, profile);
            var sw = Stopwatch.StartNew();
            while (host.RoomCode.Length == 0)
            {
                Assert.Less(sw.Elapsed.TotalSeconds, 5, "no room code");
                host.Poll();
                server.Poll();
                System.Threading.Thread.Sleep(1);
            }
            Assert.AreEqual(RelayProtocol.CodeLength, host.RoomCode.Length);
            var join = RoomClient.JoinRoom("127.0.0.1", server.Port, host.RoomCode.ToLowerInvariant(), "v1", Characters.Nez);
            PumpUntilSettled(server, host, join);
            Assert.AreEqual(ConnectState.Ready, host.State, host.Error);
            Assert.AreEqual(ConnectState.Ready, join.State, join.Error);
            return (host, join);
        }

        /// <summary>Plays a short GGPO match between the two clients' results, pumping the server; both must agree.</summary>
        static (int rollbacksA, int rollbacksB) PlayMatch(RelayServer server, RoomClient host, RoomClient join, double timeoutSeconds)
        {
            host.Dispose();
            join.Dispose();
            var settings = new MatchSettings(host.Seed, host.P1Character, host.P2Character, startHealth: 60);
            GgpoSession a = null, b = null;
            try
            {
                a = GgpoSession.CreateNetplay(FightGame.Create(settings), host.LocalPlayer, host.LocalPort, host.RemoteHost, host.RemotePort,
                                              host.FrameDelay, disconnectTimeoutMs: 10000);
                b = GgpoSession.CreateNetplay(FightGame.Create(settings), join.LocalPlayer, join.LocalPort, join.RemoteHost, join.RemotePort,
                                              join.FrameDelay, disconnectTimeoutMs: 10000);
                var logA = new NetcodeTestUtil.ConfirmedLog(a);
                var logB = new NetcodeTestUtil.ConfirmedLog(b);
                var inA = new SimTestUtil.RandomInputs(11);
                var inB = new SimTestUtil.RandomInputs(23);
                ushort nextA = inA.NextInput(), nextB = inB.NextInput();
                var sw = Stopwatch.StartNew();
                while (a.Status != SessionStatus.Finished || b.Status != SessionStatus.Finished)
                {
                    Assert.Less(sw.Elapsed.TotalSeconds, timeoutSeconds, $"timeout: A {a.Status} frame {a.Frame}, B {b.Status} frame {b.Frame}");
                    Assert.AreNotEqual(SessionStatus.Disconnected, a.Status, "A disconnected");
                    Assert.AreNotEqual(SessionStatus.Disconnected, b.Status, "B disconnected");
                    server.Poll();
                    a.Poll();
                    bool progressed = false;
                    if (a.AdvanceFrame(nextA, 0)) { nextA = inA.NextInput(); progressed = true; }
                    server.Poll();
                    b.Poll();
                    if (b.AdvanceFrame(0, nextB)) { nextB = inB.NextInput(); progressed = true; }
                    if (!progressed) server.WaitForTraffic(1);
                }
                NetcodeTestUtil.AssertSameStream(logA.Frames, logB.Frames);
                NetcodeTestUtil.AssertMatchesOffline(logA.Frames, settings);
                return (a.RollbackCount, b.RollbackCount);
            }
            finally
            {
                a?.Dispose();
                b?.Dispose();
            }
        }

        [Test]
        public void RelayRoom_MatchesThePlayers_AndForwardsAGgpoMatch()
        {
            using (var server = new RelayServer(0))
            {
                var (host, join) = Pair(server, RelayRoute.Relay);
                Assert.AreEqual(0, host.LocalPlayer);
                Assert.AreEqual(1, join.LocalPlayer);
                Assert.AreEqual(host.Seed, join.Seed);
                Assert.AreEqual(Characters.Zen, join.P1Character);
                Assert.AreEqual(Characters.Nez, host.P2Character);
                Assert.AreEqual(server.Port, host.RemotePort, "relay: GGPO talks to the server");
                Assert.AreEqual(server.Port, join.RemotePort);
                Assert.AreEqual(RelayRoute.Relay, join.Route);
                PlayMatch(server, host, join, 120);
                var room = server.FindRoom(host.RoomCode);
                Assert.IsNotNull(room);
                Assert.Greater(room.Packets[0], 100);
                Assert.Greater(room.Packets[1], 100);
                Assert.AreEqual(0, room.Dropped[0] + room.Dropped[1]);
            }
        }

        [Test]
        public void SimulatedLagAndLoss_StillConfirmIdenticalFrames_WithRollbacks()
        {
            using (var server = new RelayServer(0, seed: 77))
            {
                var (host, join) = Pair(server, RelayRoute.Relay, "rtt=80,jitter=20,loss=3");
                Assert.AreEqual(new NetworkProfile(80, 20, 30), join.Profile, "the joiner learns the room's profile");
                var (ra, rb) = PlayMatch(server, host, join, 180);
                Assert.Greater(ra + rb, 0, "lag should cause rollbacks");
                var room = server.FindRoom(host.RoomCode);
                Assert.Greater(room.Dropped[0] + room.Dropped[1], 0, "3% loss should drop packets");
                double mean = room.MeanDelayMs(0);
                Assert.That(mean, Is.InRange(40.0, 60.0), "one-way added delay = rtt/2 + jitter/2 on average");
            }
        }

        [Test]
        public void ServerCanForceItsProfile()
        {
            using (var server = new RelayServer(0, new NetworkProfile(100, 0, 0), forceProfile: true))
            {
                var (host, join) = Pair(server, RelayRoute.Relay, "none");
                Assert.AreEqual(100, join.Profile.RttMs);
                host.Dispose();
                join.Dispose();
            }
        }

        [Test]
        public void DirectRoom_IntroducesThePlayers_AndGgpoConnectsPeerToPeer()
        {
            using (var server = new RelayServer(0))
            {
                var (host, join) = Pair(server, RelayRoute.Direct, "rtt=200");
                Assert.AreEqual(join.LocalPort, host.RemotePort, "the host gets the joiner's address");
                Assert.AreEqual(host.LocalPort, join.RemotePort);
                Assert.IsTrue(join.Profile.IsNone, "no simulation: traffic doesn't pass the server");
                PlayMatch(server, host, join, 120);
                Assert.AreEqual(0, server.FindRoom(host.RoomCode).Packets[0], "nothing relayed");
            }
        }

        [Test]
        public void BadCodesFullRoomsAndOtherVersionsAreRefused()
        {
            using (var server = new RelayServer(0))
            {
                var bad = RoomClient.JoinRoom("127.0.0.1", server.Port, "ZZZZ", "v1", 0);
                PumpUntilSettled(server, bad);
                Assert.AreEqual(ConnectState.Failed, bad.State);
                StringAssert.Contains("ROOM NOT FOUND", bad.Error);

                var host = RoomClient.CreateRoom("127.0.0.1", server.Port, "v1", 0, 2, RelayRoute.Relay);
                while (host.RoomCode.Length == 0) { host.Poll(); server.Poll(); System.Threading.Thread.Sleep(1); }

                var old = RoomClient.JoinRoom("127.0.0.1", server.Port, host.RoomCode, "v0", 0);
                PumpUntilSettled(server, old);
                Assert.AreEqual(ConnectState.Failed, old.State);
                StringAssert.Contains("VERSION", old.Error);

                var join = RoomClient.JoinRoom("127.0.0.1", server.Port, host.RoomCode, "v1", 0);
                PumpUntilSettled(server, host, join);
                var third = RoomClient.JoinRoom("127.0.0.1", server.Port, host.RoomCode, "v1", 0);
                PumpUntilSettled(server, third);
                Assert.AreEqual(ConnectState.Failed, third.State);
                StringAssert.Contains("FULL", third.Error);
                host.Dispose(); join.Dispose();
            }
        }

        /// <summary>
        /// The server knows no character list (it builds without the game), so the clients check the MATCH: an unknown
        /// character or a bad frame delay fails BOTH players cleanly instead of starting a match one of them can't load.
        /// </summary>
        [TestCase(99, 0, 2)]
        [TestCase(0, 99, 2)]
        [TestCase(0, 0, 50)]
        public void InvalidMatchSettings_FailBothPlayers(int hostCharacter, int joinCharacter, int frameDelay)
        {
            using (var server = new RelayServer(0))
            {
                var host = RoomClient.CreateRoom("127.0.0.1", server.Port, "v1", hostCharacter, frameDelay, RelayRoute.Relay);
                while (host.RoomCode.Length == 0 && host.State == ConnectState.Waiting) { host.Poll(); server.Poll(); System.Threading.Thread.Sleep(1); }
                var join = RoomClient.JoinRoom("127.0.0.1", server.Port, host.RoomCode, "v1", joinCharacter);
                PumpUntilSettled(server, host, join);
                Assert.AreEqual(ConnectState.Failed, host.State);
                Assert.AreEqual(ConnectState.Failed, join.State);
                StringAssert.Contains("INVALID MATCH SETTINGS", join.Error);
                host.Dispose(); join.Dispose();
            }
        }

        [Test]
        public void CancelledRoomsDisappear_AndAnUnreachableServerTimesOut()
        {
            using (var server = new RelayServer(0))
            {
                var host = RoomClient.CreateRoom("127.0.0.1", server.Port, "v1", 0, 2, RelayRoute.Relay);
                while (host.RoomCode.Length == 0) { host.Poll(); server.Poll(); System.Threading.Thread.Sleep(1); }
                string code = host.RoomCode;
                host.Dispose();   // sends LEAVE
                var sw = Stopwatch.StartNew();
                while (server.FindRoom(code) != null && sw.Elapsed.TotalSeconds < 2) { server.Poll(); System.Threading.Thread.Sleep(1); }
                Assert.IsNull(server.FindRoom(code));
            }

            long now = 0;
            var lonely = RoomClient.JoinRoom("127.0.0.1", NetUtil.FindFreeUdpPort(), "ABCD", "v1", 0, () => now);
            lonely.Poll();
            now = RoomClient.ServerTimeoutMs + 1;
            lonely.Poll();
            Assert.AreEqual(ConnectState.Failed, lonely.State);
            StringAssert.Contains("NO RESPONSE", lonely.Error);
        }

        [Test]
        public void FinishedRoomsAreLoggedForResearch()
        {
            string dir = Path.Combine(Path.GetTempPath(), "dfir-relay-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                string code;
                using (var server = new RelayServer(0, new NetworkProfile(20, 0, 0), logDirectory: dir))
                {
                    var (host, join) = Pair(server, RelayRoute.Relay);
                    code = host.RoomCode;
                    PlayMatch(server, host, join, 120);
                }   // Dispose finishes the room and writes the logs
                string summary = File.ReadAllText(Path.Combine(dir, "rooms.csv"));
                StringAssert.Contains(code, summary);
                StringAssert.Contains("RELAY,20,0,0", summary);
                var packetLogs = Directory.GetFiles(dir, "room_*_" + code + ".csv");
                Assert.AreEqual(1, packetLogs.Length);
                string[] lines = File.ReadAllLines(packetLogs[0]);
                Assert.Greater(lines.Length, 100);
                StringAssert.EndsWith(",fwd,10", lines[1]);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        [Test]
        public void VersionsMustBeShortCsvSafeTokens()
        {
            Assert.IsTrue(RelayServer.IsValidVersion("0.1.50"));
            Assert.IsTrue(RelayServer.IsValidVersion("v1_rc-2"));
            Assert.IsFalse(RelayServer.IsValidVersion(""));
            Assert.IsFalse(RelayServer.IsValidVersion(new string('a', RelayServer.MaxVersionLength + 1)));
            Assert.IsFalse(RelayServer.IsValidVersion("=HYPERLINK(1)"));
            Assert.IsFalse(RelayServer.IsValidVersion("-1"));
            Assert.IsFalse(RelayServer.IsValidVersion("1,2"));
            Assert.IsFalse(RelayServer.IsValidVersion("1\n2"));
        }

        [Test]
        public void NetworkProfileTextRoundTrips()
        {
            Assert.IsTrue(NetworkProfile.TryParse("rtt=90,jitter=10,loss=0.5", out var p));
            Assert.AreEqual(new NetworkProfile(90, 10, 5), p);
            Assert.AreEqual("rtt=90,jitter=10,loss=0.5", p.ToSpec());
            Assert.AreEqual("+90 MS PING, 10 MS JITTER, 0.5% LOSS", p.Describe());
            Assert.IsTrue(NetworkProfile.TryParse("none", out p));
            Assert.IsTrue(p.IsNone);
            Assert.IsTrue(NetworkProfile.TryParse("loss=2", out p));
            Assert.AreEqual(20, p.LossPermille);
            Assert.IsFalse(NetworkProfile.TryParse("rtt=fast", out _));
            Assert.IsFalse(NetworkProfile.TryParse("speed=3", out _));
            // M-NET-4: non-finite values are refused, huge ones clamp to the maximum instead of wrapping to 0.
            Assert.IsFalse(NetworkProfile.TryParse("rtt=NaN", out _));
            Assert.IsFalse(NetworkProfile.TryParse("loss=Infinity", out _));
            Assert.IsTrue(NetworkProfile.TryParse("rtt=1e30,loss=1e30", out p));
            Assert.AreEqual(NetworkProfile.MaxRttMs, p.RttMs);
            Assert.AreEqual(NetworkProfile.MaxLossPermille, p.LossPermille);
        }

        /// <summary>D-1: the netplay compatibility key (version + simulation fingerprint) is a valid relay / handshake field.</summary>
        [Test]
        public void NetVersion_CarriesTheFingerprint_AndIsAValidVersionField()
        {
            string v = DFIR.Core.Sim.FightGame.NetVersion;
            StringAssert.EndsWith(DFIR.Core.Sim.FightGame.Fingerprint, v);
            StringAssert.StartsWith(DFIR.Core.Sim.FightGame.DFIRVersion, v);
            Assert.IsTrue(RelayServer.IsValidVersion(v), v);
            Assert.IsTrue(RelayProtocol.IsSafeField(v), v);
        }

        /// <summary>M-NET-3: addresses GGPO's sendto cannot use must be refused, not reach its ASSERT.</summary>
        [Test]
        public void UnusableIPv4RangesAreRefused()
        {
            foreach (string bad in new[] { "0.0.0.0", "0.1.2.3", "224.0.0.1", "239.255.255.250", "240.0.0.1", "255.255.255.255" })
                Assert.Throws<System.ArgumentException>(() => NetUtil.ResolveIPv4(bad), bad);
            // ...and the relay's DIRECT match address field (RoomClient) refuses the same ranges.
            foreach (string bad in new[] { "0.0.0.0", "0.1.2.3", "224.0.0.1", "240.0.0.1", "255.255.255.255", "1.2.3" })
                Assert.IsFalse(RelayProtocol.TryParseIPv4(bad, out _), bad);
            Assert.IsTrue(RelayProtocol.TryParseIPv4("223.255.255.254", out _));
            Assert.AreEqual("127.0.0.1", NetUtil.ResolveIPv4("127.0.0.1"));
            Assert.AreEqual("223.255.255.254", NetUtil.ResolveIPv4("223.255.255.254"));
        }

        /// <summary>M-NET-3: a host name is looked up in the background, so creating the client never blocks.</summary>
        [Test]
        public void AnUnknownServerNameFailsWithoutBlocking()
        {
            var sw = Stopwatch.StartNew();
            var client = RoomClient.JoinRoom("no-such-host.invalid", 7100, "ABCD", "v1", 0);
            Assert.Less(sw.ElapsedMilliseconds, 500, "JoinRoom blocked on DNS");
            try
            {
                while (client.State == ConnectState.Waiting && sw.Elapsed.TotalSeconds < RoomClient.ServerTimeoutMs / 1000.0 + 2)
                {
                    client.Poll();
                    System.Threading.Thread.Sleep(5);
                }
                Assert.AreEqual(ConnectState.Failed, client.State);
                StringAssert.Contains("SERVER ADDRESS NOT FOUND", client.Error);
            }
            finally
            {
                client.Dispose();
            }
        }
    }
}
