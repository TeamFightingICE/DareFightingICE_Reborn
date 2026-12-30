// GgpoPredictionTests.cs
// The DFIR GGPO fork (ggpo_set_input_predictor, Tools/ggpo-dfir-prediction.patch) with real GGPO peers in-process:
// both peers replay a recorded match frame by frame through a relay that delays every packet by a fixed number of
// pump ticks (so latency is in frames, like RollbackEmulator). Checks that every predictor still gives both peers
// the same confirmed frames as an offline replay, that STANDARD through the callback behaves like upstream GGPO,
// and that a player profile that knows the remote player removes most of the rollbacks.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DFIR.Core;
using DFIR.Core.AI;
using DFIR.Core.Prediction;
using DFIR.Core.Sim;
using DFIR.Netcode;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class GgpoPredictionTests
    {
        const int StartHealth = 600;   // shorter rounds keep the test fast

        sealed class Recording
        {
            public MatchSettings Settings;
            public ushort[] P1, P2;
            public byte[] P1Situations;
        }

        static Recording Record(IFighterAI p1, IFighterAI p2, int seed)
        {
            var settings = new MatchSettings(seed, Characters.Zen, Characters.Zen, StartHealth);
            var g = FightGame.Create(settings);
            p1.Reset(0, seed);
            p2.Reset(1, seed);
            var a = new List<ushort>(); var b = new List<ushort>(); var sa = new List<byte>();
            while (!g.IsFinished)
            {
                sa.Add((byte)Situation.Of(g.State, 0));
                ushort x = GgpoSessionBase.Sanitize(p1.Decide(g.State));
                ushort y = GgpoSessionBase.Sanitize(p2.Decide(g.State));
                a.Add(x); b.Add(y);
                g.Step(x, y);
            }
            return new Recording { Settings = settings, P1 = a.ToArray(), P2 = b.ToArray(), P1Situations = sa.ToArray() };
        }

        struct Result
        {
            public int RollbacksA, RollbacksB, PredictedB;
        }

        /// <summary>
        /// Runs the recorded match on two real GGPO peers (A = P1, B = P2, frame delay 0) through a relay that holds
        /// every packet for 'lagTicks' pump ticks. 'predictorForB' guesses P1's inputs on B (null = upstream GGPO).
        /// </summary>
        static Result Run(Recording rec, int lagTicks, IInputPredictor predictorForB)
        {
            int buffersBefore = GgpoSessionBase.OutstandingNativeBuffers;
            int portA = NetUtil.FindFreeUdpPort();
            int portB = NetUtil.FindFreeUdpPort(portA);
            var relay = new FrameRelay(portA, portB) { LagTicks = lagTicks };
            var gameA = FightGame.Create(rec.Settings);
            var gameB = FightGame.Create(rec.Settings);
            GgpoSession a = null, b = null;
            try
            {
                a = GgpoSession.CreateNetplay(gameA, 0, portA, "127.0.0.1", relay.PortForA, frameDelay: 0, disconnectTimeoutMs: 10000);
                b = GgpoSession.CreateNetplay(gameB, 1, portB, "127.0.0.1", relay.PortForB, frameDelay: 0, disconnectTimeoutMs: 10000);
                if (predictorForB != null) Assert.AreEqual(GGPOErrorCode.GGPO_OK, b.SetInputPredictor(predictorForB, 0));
                var logA = new NetcodeTestUtil.ConfirmedLog(a);
                var logB = new NetcodeTestUtil.ConfirmedLog(b);

                var sw = Stopwatch.StartNew();
                long tick = 0;
                ushort In(ushort[] s, int f) => f < s.Length ? s[f] : (ushort)0;
                while (a.Status != SessionStatus.Finished || b.Status != SessionStatus.Finished)
                {
                    if (sw.Elapsed.TotalSeconds > 240) Assert.Fail($"Timeout: A frame {a.Frame} {a.Status}, B frame {b.Frame} {b.Status}");
                    Assert.AreNotEqual(SessionStatus.Disconnected, a.Status, "A disconnected");
                    Assert.AreNotEqual(SessionStatus.Disconnected, b.Status, "B disconnected");
                    relay.Pump(tick);
                    a.Poll();
                    a.AdvanceFrame(In(rec.P1, a.Frame), 0);
                    relay.Pump(tick);
                    b.Poll();
                    b.AdvanceFrame(0, In(rec.P2, b.Frame));
                    tick++;
                    if (a.Status == SessionStatus.Synchronizing || b.Status == SessionStatus.Synchronizing) System.Threading.Thread.Sleep(1);
                }

                NetcodeTestUtil.AssertSameStream(logA.Frames, logB.Frames);
                NetcodeTestUtil.AssertMatchesOffline(logA.Frames, rec.Settings);
                for (int f = 0; f < rec.P1.Length; f++)
                    if (logA.Frames[f].P1 != rec.P1[f] || logA.Frames[f].P2 != rec.P2[f]) Assert.Fail("confirmed inputs differ from the recording at frame " + f);
                return new Result { RollbacksA = a.RollbackCount, RollbacksB = b.RollbackCount, PredictedB = b.PredictedFrames };
            }
            finally
            {
                a?.Dispose();
                b?.Dispose();
                relay.Dispose();
                Assert.AreEqual(buffersBefore, GgpoSessionBase.OutstandingNativeBuffers, "leaked native state buffers");
            }
        }

        [Test]
        public void Predictors_ThroughForkedGgpo_AgreeWithOfflineReplay_AndAProfileRollsBackLess()
        {
            var train = Record(new MetronomeAi(), new CpuAi(), 101);
            var profile = new InputProfile();
            profile.AddStream(train.P1, train.P1Situations, train.P1.Length);
            var rec = Record(new MetronomeAi(), PersonaAi.Create("TURTLE"), 102);

            var upstream = Run(rec, 3, null);
            var standard = Run(rec, 3, InputPredictors.Create(PredictorType.Standard, null, null));
            var player = Run(rec, 3, InputPredictors.Create(PredictorType.Player, profile, null));

            // The offline emulator on the same recording (B's view: remote = P1).
            int Emulated(IInputPredictor p, int lag) => RollbackEmulator.Run(rec.Settings, new[] { rec.P1, rec.P2 }, rec.P1.Length, 0, p,
                RollbackEmulator.Arrivals(rec.P1.Length, lag, 0, 1)).Rollbacks;
            int emuStandard = Emulated(new StandardPredictor(), 3);
            int emuPlayer = Emulated(InputPredictors.Create(PredictorType.Player, profile, null), 3);

            TestContext.WriteLine($"B rollbacks: upstream {upstream.RollbacksB}, STANDARD callback {standard.RollbacksB}, PLAYER {player.RollbacksB} " +
                                  $"(A: {upstream.RollbacksA}, {standard.RollbacksA}, {player.RollbacksA}); predicted frames {standard.PredictedB}, {player.PredictedB}; " +
                                  $"emulator STANDARD {emuStandard}, PLAYER {emuPlayer}");
            Assert.That(upstream.RollbacksB, Is.InRange(emuStandard * 90 / 100, emuStandard * 110 / 100),
                        "real GGPO and RollbackEmulator should roll back about as often for the same inputs");
            Assert.That(player.RollbacksB, Is.InRange(emuPlayer * 90 / 100 - 5, emuPlayer * 110 / 100 + 5),
                        "...with a profile predictor too");
            Assert.Greater(upstream.RollbacksB, 50, "the test needs rollbacks to compare");
            Assert.Greater(standard.PredictedB, 0, "the callback must be used");
            Assert.That(standard.RollbacksB, Is.InRange(upstream.RollbacksB * 85 / 100, upstream.RollbacksB * 115 / 100),
                        "STANDARD through the callback guesses exactly like GGPO (counts differ only by network timing)");
            Assert.Less(player.RollbacksB, upstream.RollbacksB / 2, "a profile of a 96-frame loop removes most rollbacks");
        }

        [Test]
        public void SetInputPredictor_IsRefusedOnceTheMatchHasStarted_AndNullRestoresUpstream()
        {
            var game = NetcodeTestUtil.NewMatch(3);
            using (var s = GgpoSession.CreateNetplay(game, 0, NetUtil.FindFreeUdpPort(), "127.0.0.1", NetUtil.FindFreeUdpPort(), frameDelay: 0))
            {
                Assert.AreEqual(GGPOErrorCode.GGPO_OK, s.SetInputPredictor(new StandardPredictor(), 1));
                Assert.IsNotNull(s.InputPredictor);
                Assert.AreEqual(GGPOErrorCode.GGPO_OK, s.SetInputPredictor(null, 0));
                Assert.IsNull(s.InputPredictor);
                Assert.Throws<ArgumentOutOfRangeException>(() => s.SetInputPredictor(new StandardPredictor(), 2));
            }
        }

        /// <summary>UDP man-in-the-middle that holds every packet for LagTicks pump ticks (no loss, no reordering).</summary>
        sealed class FrameRelay : IDisposable
        {
            readonly Socket sockA, sockB;
            readonly IPEndPoint peerA, peerB;
            readonly List<(long due, bool toB, byte[] data)> pending = new List<(long, bool, byte[])>();
            readonly byte[] buffer = new byte[2048];
            public int LagTicks = 3;

            public FrameRelay(int peerAPort, int peerBPort)
            {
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

            public void Pump(long tick)
            {
                Receive(sockA, true, tick);
                Receive(sockB, false, tick);
                int sent = 0;
                while (sent < pending.Count && pending[sent].due <= tick)
                {
                    var p = pending[sent++];
                    try { if (p.toB) sockB.SendTo(p.data, peerB); else sockA.SendTo(p.data, peerA); }
                    catch (SocketException) { }
                }
                if (sent > 0) pending.RemoveRange(0, sent);
            }

            void Receive(Socket s, bool toB, long tick)
            {
                for (; ; )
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
                    var data = new byte[len];
                    Buffer.BlockCopy(buffer, 0, data, 0, len);
                    pending.Add((tick + LagTicks, toB, data));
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
