// NetplayHandshakeTests.cs
// The in-game HOST / JOIN handshake that precedes a GGPO netplay session: both sides learn each
// other's endpoint and the match settings, mismatched versions / extra joiners are refused, and the
// learned values start a real GGPO match that both peers agree on frame by frame.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DFIR.Core.Sim;
using DFIR.Netcode;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class NetplayHandshakeTests
    {
        static void PumpUntilSettled(params NetplayHandshake[] peers)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                bool waiting = false;
                foreach (var p in peers)
                {
                    p.Poll();
                    if (p.State == ConnectState.Waiting) waiting = true;
                }
                if (!waiting) return;
                Assert.Less(sw.Elapsed.TotalSeconds, 5, "handshake did not finish");
                System.Threading.Thread.Sleep(1);
            }
        }

        [Test]
        public void HostAndJoinerLearnEachOtherAndTheSettings_ThenPlayAGgpoMatch()
        {
            int port = NetUtil.FindFreeUdpPort();
            var host = NetplayHandshake.Host(port, "test-1", Characters.Garnet, seed: 42, frameDelay: 3);
            var join = NetplayHandshake.Join("127.0.0.1", port, "test-1", Characters.Lud);
            try
            {
                PumpUntilSettled(host, join);
                Assert.AreEqual(ConnectState.Ready, host.State, host.Error);
                Assert.AreEqual(ConnectState.Ready, join.State, join.Error);

                Assert.AreEqual(0, host.LocalPlayer);
                Assert.AreEqual(1, join.LocalPlayer);
                Assert.AreEqual(port, host.LocalPort);
                Assert.AreEqual(port, join.RemotePort);
                Assert.AreEqual(join.LocalPort, host.RemotePort);
                Assert.AreEqual("127.0.0.1", host.RemoteHost);
                foreach (var h in new[] { host, join })
                {
                    Assert.AreEqual(Characters.Garnet, h.P1Character);
                    Assert.AreEqual(Characters.Lud, h.P2Character);
                    Assert.AreEqual(42, h.Seed);
                    Assert.AreEqual(3, h.FrameDelay);
                }
            }
            finally
            {
                host.Dispose();
                join.Dispose();
            }

            // The learned ports / addresses start GGPO directly (the handshake sockets are closed now).
            var settings = new MatchSettings(host.Seed, host.P1Character, host.P2Character, startHealth: 60);
            var gameA = FightGame.Create(settings);
            var gameB = FightGame.Create(new MatchSettings(join.Seed, join.P1Character, join.P2Character, startHealth: 60));
            GgpoSession a = null, b = null;
            try
            {
                a = GgpoSession.CreateNetplay(gameA, host.LocalPlayer, host.LocalPort, host.RemoteHost, host.RemotePort, host.FrameDelay);
                b = GgpoSession.CreateNetplay(gameB, join.LocalPlayer, join.LocalPort, join.RemoteHost, join.RemotePort, join.FrameDelay);
                var logA = new NetcodeTestUtil.ConfirmedLog(a);
                var logB = new NetcodeTestUtil.ConfirmedLog(b);
                NetcodeTestUtil.PumpUntilFinished(a, b, null, 3, 180);
                NetcodeTestUtil.AssertSameStream(logA.Frames, logB.Frames);
                NetcodeTestUtil.AssertMatchesOffline(logA.Frames, settings);
            }
            finally
            {
                a?.Dispose();
                b?.Dispose();
            }
        }

        [Test]
        public void DifferentGameVersionsAreRefused()
        {
            int port = NetUtil.FindFreeUdpPort();
            var host = NetplayHandshake.Host(port, "0.1.5", 0, 1, 2);
            var join = NetplayHandshake.Join("127.0.0.1", port, "0.1.4", 0);
            try
            {
                var sw = Stopwatch.StartNew();
                while (join.State == ConnectState.Waiting && sw.Elapsed.TotalSeconds < 5)
                {
                    join.Poll();
                    host.Poll();
                    System.Threading.Thread.Sleep(1);
                }
                Assert.AreEqual(ConnectState.Failed, join.State);
                StringAssert.Contains("VERSION", join.Error);
                Assert.AreEqual(ConnectState.Waiting, host.State, "the host keeps waiting for a matching player");
            }
            finally
            {
                host.Dispose();
                join.Dispose();
            }
        }

        /// <summary>Character ids and the frame delay come from the other PC: out-of-range values are refused at the handshake.</summary>
        [Test]
        public void UnknownCharactersAndBadSettingsAreRefused()
        {
            void Pump(NetplayHandshake h, NetplayHandshake j)
            {
                var sw = Stopwatch.StartNew();
                while (j.State == ConnectState.Waiting && sw.Elapsed.TotalSeconds < 5)
                {
                    j.Poll();
                    h.Poll();
                    System.Threading.Thread.Sleep(1);
                }
            }

            int port = NetUtil.FindFreeUdpPort();
            var host = NetplayHandshake.Host(port, "v", 0, 1, 2);
            var join = NetplayHandshake.Join("127.0.0.1", port, "v", 99);
            try
            {
                Pump(host, join);
                Assert.AreEqual(ConnectState.Failed, join.State);
                StringAssert.Contains("INVALID CHARACTER", join.Error);
                Assert.AreEqual(ConnectState.Waiting, host.State, "the host keeps waiting for a valid player");
            }
            finally
            {
                host.Dispose();
                join.Dispose();
            }

            port = NetUtil.FindFreeUdpPort();
            host = NetplayHandshake.Host(port, "v", 0, 1, frameDelay: 50);
            join = NetplayHandshake.Join("127.0.0.1", port, "v", 0);
            try
            {
                Pump(host, join);
                Assert.AreEqual(ConnectState.Failed, join.State);
                StringAssert.Contains("INVALID MATCH SETTINGS", join.Error);
            }
            finally
            {
                host.Dispose();
                join.Dispose();
            }
        }

        [Test]
        public void ASecondJoinerIsRefused()
        {
            int port = NetUtil.FindFreeUdpPort();
            var host = NetplayHandshake.Host(port, "v", 0, 1, 2);
            var first = NetplayHandshake.Join("127.0.0.1", port, "v", 0);
            var second = NetplayHandshake.Join("127.0.0.1", port, "v", 0);
            try
            {
                // Let the host accept the first joiner, but keep the first joiner from answering (no START yet).
                var sw = Stopwatch.StartNew();
                first.Poll();
                while (host.RemotePort == 0 && sw.Elapsed.TotalSeconds < 5) { host.Poll(); System.Threading.Thread.Sleep(1); }
                Assert.AreEqual(first.LocalPort, host.RemotePort);
                while (second.State == ConnectState.Waiting && sw.Elapsed.TotalSeconds < 5)
                {
                    second.Poll();
                    host.Poll();
                    System.Threading.Thread.Sleep(1);
                }
                Assert.AreEqual(ConnectState.Failed, second.State);
                StringAssert.Contains("ALREADY", second.Error);
                PumpUntilSettled(host, first);
                Assert.AreEqual(ConnectState.Ready, host.State);
                Assert.AreEqual(ConnectState.Ready, first.State);
            }
            finally
            {
                host.Dispose();
                first.Dispose();
                second.Dispose();
            }
        }

        [Test]
        public void JoiningNobodyTimesOut()
        {
            long now = 0;
            int port = NetUtil.FindFreeUdpPort();
            var join = NetplayHandshake.Join("127.0.0.1", port, "v", 0, timeoutMs: 1000, clockMs: () => now);
            try
            {
                join.Poll();
                Assert.AreEqual(ConnectState.Waiting, join.State);
                now = 1000;
                join.Poll();
                Assert.AreEqual(ConnectState.Failed, join.State);
                StringAssert.Contains("NO ANSWER", join.Error);
            }
            finally
            {
                join.Dispose();
            }
        }

        /// <summary>M-NET-1: a HELLO that is never followed by START must not lock the host forever.</summary>
        [Test]
        public void AWelcomedJoinerThatNeverStartsIsDroppedAfterTheTimeout()
        {
            long now = 0;
            int port = NetUtil.FindFreeUdpPort();
            var host = NetplayHandshake.Host(port, "v", 0, 1, 2, clockMs: () => now);
            NetplayHandshake join = null;
            try
            {
                using (var ghost = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    ghost.SendTo(System.Text.Encoding.ASCII.GetBytes("DFIR1|HELLO|v|0"), new IPEndPoint(IPAddress.Loopback, port));
                    var sw = Stopwatch.StartNew();
                    while (host.RemotePort == 0 && sw.Elapsed.TotalSeconds < 5) { host.Poll(); System.Threading.Thread.Sleep(1); }
                    Assert.AreNotEqual(0, host.RemotePort, "the ghost was welcomed");
                }
                now = NetplayHandshake.WelcomeTimeoutMs;
                host.Poll();
                Assert.AreEqual(0, host.RemotePort, "the ghost was dropped");

                join = NetplayHandshake.Join("127.0.0.1", port, "v", 0);
                PumpUntilSettled(host, join);
                Assert.AreEqual(ConnectState.Ready, host.State, host.Error);
                Assert.AreEqual(ConnectState.Ready, join.State, join.Error);
            }
            finally
            {
                host.Dispose();
                join?.Dispose();
            }
        }

        [Test]
        public void HostingOnAnInvalidPortFailsCleanly()
        {
            var host = NetplayHandshake.Host(70000, "v", 0, 1, 2);
            Assert.AreEqual(ConnectState.Failed, host.State);
            StringAssert.Contains("BAD PORT", host.Error);
        }

        [Test]
        public void HostingOnABusyPortFails()
        {
            using (var busy = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true })
            {
                busy.Bind(new IPEndPoint(IPAddress.Any, 0));
                int port = ((IPEndPoint)busy.LocalEndPoint).Port;
                var host = NetplayHandshake.Host(port, "v", 0, 1, 2);
                Assert.AreEqual(ConnectState.Failed, host.State);
                StringAssert.Contains("NOT AVAILABLE", host.Error);
            }
        }
    }
}
