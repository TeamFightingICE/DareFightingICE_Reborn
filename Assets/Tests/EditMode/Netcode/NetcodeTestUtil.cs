// NetcodeTestUtil.cs
// Helpers for the GGPO session tests: confirmed-frame capture, offline re-simulation,
// a working-directory scope for GGPO's synctest log files, a two-peer pump loop and a
// lossy/latent UDP relay that sits between two in-process GGPO peers.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using DFIR.Core;
using DFIR.Core.Sim;
using DFIR.Netcode;
using NUnit.Framework;

namespace DFIR.Tests
{
    static class NetcodeTestUtil
    {
        /// <summary>Subscribes to FrameConfirmed and checks the stream is in order and gap-free.</summary>
        public sealed class ConfirmedLog
        {
            public readonly List<ConfirmedFrame> Frames = new List<ConfirmedFrame>();

            public ConfirmedLog(ISession session)
            {
                session.FrameConfirmed += OnFrame;
            }

            void OnFrame(int frame, ushort p1, ushort p2, uint checksum)
            {
                Assert.AreEqual(Frames.Count, frame, "FrameConfirmed out of order / gap");
                Frames.Add(new ConfirmedFrame(frame, p1, p2, checksum));
            }
        }

        public static FightGame NewMatch(int seed = 7, int startHealth = 0)
        {
            return FightGame.Create(new MatchSettings(seed, Characters.Zen, Characters.Zen, startHealth));
        }

        /// <summary>Re-simulates the confirmed inputs offline and checks every checksum; the last frame must finish the match.</summary>
        public static void AssertMatchesOffline(List<ConfirmedFrame> frames, MatchSettings settings)
        {
            Assert.IsTrue(frames.Count > 0, "no confirmed frames");
            var g = FightGame.Create(settings);
            for (int i = 0; i < frames.Count; i++)
            {
                var c = frames[i];
                Assert.AreEqual(i, c.Frame);
                Assert.IsFalse(g.IsFinished, "match finished before frame " + i);
                g.Step(c.P1, c.P2);
                if (g.Checksum() != c.ChecksumAfter) Assert.Fail("Offline checksum mismatch at frame " + i);
            }
            Assert.IsTrue(g.IsFinished, "the last confirmed frame must finish the match");
        }

        public static void AssertSameStream(List<ConfirmedFrame> a, List<ConfirmedFrame> b)
        {
            Assert.AreEqual(a.Count, b.Count, "stream lengths differ");
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i].Frame != b[i].Frame || a[i].P1 != b[i].P1 || a[i].P2 != b[i].P2 || a[i].ChecksumAfter != b[i].ChecksumAfter)
                    Assert.Fail("Streams differ at " + i + ": " + a[i] + " vs " + b[i]);
            }
        }

        /// <summary>
        /// Runs GGPO's synctest with the process working directory in a temp folder, because the
        /// upstream backend writes synclogs\*.log relative to it on every frame.
        /// All GGPO entry points are bound first: the Unity editor resolves Assets/Plugins/x86_64/GGPO.dll
        /// relative to the working directory, so a P/Invoke bound after the change throws DllNotFoundException.
        /// </summary>
        public sealed class TempWorkingDirectory : IDisposable
        {
            readonly string previous;
            public readonly string Path;

            public TempWorkingDirectory()
            {
                System.Runtime.InteropServices.Marshal.PrelinkAll(typeof(GgpoNative));
                previous = Directory.GetCurrentDirectory();
                Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dfir-ggpo-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
                Directory.SetCurrentDirectory(Path);
            }

            public void Dispose()
            {
                Directory.SetCurrentDirectory(previous);
                try { Directory.Delete(Path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// Pumps two peers alternately (Poll + AdvanceFrame with random local inputs, VectorWar
        /// style) until both report Finished. Optionally pumps a relay. Fails on the wall-clock limit.
        /// </summary>
        public static void PumpUntilFinished(GgpoSession a, GgpoSession b, UdpRelay relay, int seed, double timeoutSeconds)
        {
            var inA = new SimTestUtil.RandomInputs((uint)seed * 2654435761u + 1);
            var inB = new SimTestUtil.RandomInputs((uint)seed * 40503u + 99);
            var sw = Stopwatch.StartNew();
            ushort nextA = inA.NextInput(), nextB = inB.NextInput();
            while (a.Status != SessionStatus.Finished || b.Status != SessionStatus.Finished)
            {
                if (sw.Elapsed.TotalSeconds > timeoutSeconds)
                    Assert.Fail($"Timeout: A {a.Status} frame {a.Frame} confirmed {a.ConfirmedFrameCount}, B {b.Status} frame {b.Frame} confirmed {b.ConfirmedFrameCount}");
                Assert.AreNotEqual(SessionStatus.Disconnected, a.Status, "A disconnected");
                Assert.AreNotEqual(SessionStatus.Disconnected, b.Status, "B disconnected");

                bool progressed = false;
                if (relay != null) relay.Pump();
                a.Poll();
                // A is P1, B is P2: each only supplies its own slot.
                if (a.AdvanceFrame(nextA, 0)) { nextA = inA.NextInput(); progressed = true; }
                if (relay != null) relay.Pump();
                b.Poll();
                if (b.AdvanceFrame(0, nextB)) { nextB = inB.NextInput(); progressed = true; }
                if (!progressed && relay != null) System.Threading.Thread.Sleep(1);
            }
        }

        /// <summary>
        /// UDP man-in-the-middle for two GGPO peers: peer A talks to PortForA, peer B to PortForB.
        /// Each datagram is dropped with probability LossPercent, otherwise delivered after a seeded
        /// latency in [MinLatencyMs, MaxLatencyMs] plus occasional extra delay, so packets reorder.
        /// </summary>
        public sealed class UdpRelay : IDisposable
        {
            struct Pending
            {
                public long DueTicks;
                public long Seq;
                public bool ToB;
                public byte[] Data;
            }

            readonly Socket sockA, sockB;
            readonly IPEndPoint peerA, peerB;
            readonly Random rng;
            readonly Stopwatch clock = Stopwatch.StartNew();
            readonly List<Pending> pending = new List<Pending>();
            readonly byte[] buffer = new byte[2048];
            long seq;

            public int MinLatencyMs = 30, MaxLatencyMs = 120, LossPercent = 10, ReorderPercent = 10, ReorderExtraMs = 40;
            public int Forwarded, Dropped, Reordered;

            public UdpRelay(int peerAPort, int peerBPort, int seed)
            {
                rng = new Random(seed);
                peerA = new IPEndPoint(IPAddress.Loopback, peerAPort);
                peerB = new IPEndPoint(IPAddress.Loopback, peerBPort);
                sockA = Open();
                sockB = Open();
            }

            public int PortForA => ((IPEndPoint)sockA.LocalEndPoint).Port;
            public int PortForB => ((IPEndPoint)sockB.LocalEndPoint).Port;

            static Socket Open()
            {
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                s.Blocking = false;
                try { s.IOControl(unchecked((int)0x9800000C), new byte[4], null); } // SIO_UDP_CONNRESET off (Windows)
                catch (SocketException) { }
                catch (PlatformNotSupportedException) { }
                return s;
            }

            public void Pump()
            {
                Receive(sockA, true);  // from A, deliver to B
                Receive(sockB, false); // from B, deliver to A
                long now = clock.ElapsedTicks;
                // Deliver due packets in due-time order (ties by arrival order).
                pending.Sort((x, y) => x.DueTicks != y.DueTicks ? x.DueTicks.CompareTo(y.DueTicks) : x.Seq.CompareTo(y.Seq));
                int sent = 0;
                while (sent < pending.Count && pending[sent].DueTicks <= now)
                {
                    var p = pending[sent++];
                    try
                    {
                        if (p.ToB) sockB.SendTo(p.Data, peerB);
                        else sockA.SendTo(p.Data, peerA);
                        Forwarded++;
                    }
                    catch (SocketException) { }
                }
                if (sent > 0) pending.RemoveRange(0, sent);
            }

            void Receive(Socket s, bool toB)
            {
                for (;;)
                {
                    int len;
                    try
                    {
                        if (s.Available <= 0) return;
                        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                        len = s.ReceiveFrom(buffer, ref from);
                    }
                    catch (SocketException) { return; }
                    if (len <= 0) continue;
                    if (rng.Next(100) < LossPercent) { Dropped++; continue; }
                    int ms = rng.Next(MinLatencyMs, MaxLatencyMs + 1);
                    if (rng.Next(100) < ReorderPercent) { ms += ReorderExtraMs; Reordered++; }
                    var data = new byte[len];
                    Buffer.BlockCopy(buffer, 0, data, 0, len);
                    pending.Add(new Pending
                    {
                        DueTicks = clock.ElapsedTicks + ms * Stopwatch.Frequency / 1000,
                        Seq = seq++,
                        ToB = toB,
                        Data = data,
                    });
                }
            }

            public void Dispose()
            {
                sockA.Dispose();
                sockB.Dispose();
            }
        }
    }
}
