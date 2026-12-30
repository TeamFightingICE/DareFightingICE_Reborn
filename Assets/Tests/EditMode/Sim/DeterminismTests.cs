// DeterminismTests.cs
// Rollback / replay guarantees: same inputs => same states, save/load is exact,
// Checksum() == Fnv1a(SaveState()).

using System.Collections.Generic;
using DFIR.Core;
using DFIR.Core.Sim;
using NUnit.Framework;
using static DFIR.Tests.SimTestUtil;

namespace DFIR.Tests
{
    public class DeterminismTests
    {
        [Test]
        public void SameRandomInputs_FullMatch_IdenticalChecksumEveryFrame()
        {
            var a = NewGame();
            var b = NewGame();
            var ra1 = new RandomInputs(11); var ra2 = new RandomInputs(22);
            var rb1 = new RandomInputs(11); var rb2 = new RandomInputs(22);
            int hits = 0, lastSerial = 0;
            while (!a.IsFinished)
            {
                a.Step(ra1.NextInput(), ra2.NextInput());
                b.Step(rb1.NextInput(), rb2.NextInput());
                Assert.AreEqual(a.Checksum(), b.Checksum(), "Desync at frame " + a.Frame);
                int serial = P1(a).HitSerial + P2(a).HitSerial;
                if (serial != lastSerial) { hits++; lastSerial = serial; }
                Assert.IsTrue(a.Frame < 20000, "match never ended");
            }
            Assert.IsTrue(b.IsFinished);
            Assert.IsTrue(hits > 0, "random match should contain some hits");
        }

        [Test]
        public void DifferentInputs_ProduceDifferentChecksums()
        {
            var a = NewGame();
            var b = NewGame();
            SkipToFighting(a);
            SkipToFighting(b);
            a.Step(Right, 0);
            b.Step(Left, 0);
            Assert.AreNotEqual(a.Checksum(), b.Checksum());
        }

        [Test]
        public void Checksum_EqualsFnv1aOfSaveState_ThroughoutMatch()
        {
            var g = NewGame();
            var r1 = new RandomInputs(5); var r2 = new RandomInputs(6);
            while (!g.IsFinished)
            {
                g.Step(r1.NextInput(), r2.NextInput());
                if (g.Frame % 97 == 0)
                    Assert.AreEqual(StateHash.Fnv1a(g.SaveState()), g.Checksum());
            }
            Assert.AreEqual(StateHash.Fnv1a(g.SaveState()), g.Checksum());
        }

        [Test]
        public void SaveLoad_MidMatch_ThenContinue_MatchesUninterrupted()
        {
            var g = NewGame();
            var r1 = new RandomInputs(101); var r2 = new RandomInputs(202);
            for (int i = 0; i < 1500; i++) g.Step(r1.NextInput(), r2.NextInput());

            byte[] snapshot = g.SaveState();
            int snapFrame = g.Frame;

            // Continue the original and record the future.
            var inputs = new List<ushort[]>();
            var sums = new List<uint>();
            for (int i = 0; i < 1500; i++)
            {
                var pair = new[] { r1.NextInput(), r2.NextInput() };
                inputs.Add(pair);
                g.Step(pair[0], pair[1]);
                sums.Add(g.Checksum());
            }

            // Roll the same game back and resimulate.
            g.LoadState(snapshot);
            Assert.AreEqual(snapFrame, g.Frame);
            for (int i = 0; i < inputs.Count; i++)
            {
                g.Step(inputs[i][0], inputs[i][1]);
                Assert.AreEqual(sums[i], g.Checksum(), "rollback resim diverged at step " + i);
            }

            // Load into a completely separate game (a peer / replay) and resimulate.
            var other = NewGame(0, 999);
            other.LoadState(snapshot);
            for (int i = 0; i < inputs.Count; i++)
            {
                other.Step(inputs[i][0], inputs[i][1]);
                Assert.AreEqual(sums[i], other.Checksum(), "peer resim diverged at step " + i);
            }
        }

        [Test]
        public void LoadState_OverwritesEverything()
        {
            var a = NewGame();
            var r1 = new RandomInputs(1); var r2 = new RandomInputs(2);
            for (int i = 0; i < 900; i++) a.Step(r1.NextInput(), r2.NextInput());
            byte[] snapshot = a.SaveState();

            var b = NewGame(500, 77);
            var q1 = new RandomInputs(3); var q2 = new RandomInputs(4);
            for (int i = 0; i < 2500; i++) b.Step(q1.NextInput(), q2.NextInput());

            b.LoadState(snapshot);
            Assert.AreEqual(snapshot, b.SaveState());
            Assert.AreEqual(a.Checksum(), b.Checksum());
        }

        [Test]
        public void SaveState_IsStableAndRepeatable()
        {
            var g = NewGame();
            Run(g, 300, Right, Left);
            Assert.AreEqual(g.SaveState(), g.SaveState());
            uint c = g.Checksum();
            Assert.AreEqual(c, g.Checksum());
        }

        [Test]
        public void LoadState_Garbage_ThrowsAndLeavesStateIntact()
        {
            var g = NewGame();
            Run(g, 200, Right, 0);
            byte[] before = g.SaveState();
            byte[] truncated = new byte[before.Length / 2];
            System.Array.Copy(before, truncated, truncated.Length);
            Assert.Throws<System.FormatException>(() => g.LoadState(truncated));
            Assert.AreEqual(before, g.SaveState());
        }

        [Test]
        public void MatchSettings_BytesRoundTrip()
        {
            var s = new MatchSettings(-12345, Characters.Zen, Characters.Zen, 4321);
            var back = MatchSettings.FromBytes(s.ToBytes());
            Assert.AreEqual(s.Seed, back.Seed);
            Assert.AreEqual(s.P1Character, back.P1Character);
            Assert.AreEqual(s.P2Character, back.P2Character);
            Assert.AreEqual(s.StartHealth, back.StartHealth);
            Assert.IsTrue(s.Equals(back));
        }

        [Test]
        public void SameSettings_SameInitialChecksum()
        {
            Assert.AreEqual(NewGame(0, 42).Checksum(), NewGame(0, 42).Checksum());
            Assert.AreEqual(0, NewGame().Frame);
        }

        [Test]
        public void StartButton_IsIgnoredBySimulation()
        {
            var a = NewGame();
            var b = NewGame();
            Run(a, 400, (ushort)InputBits.Start, 0);
            Run(b, 400, 0, 0);
            Assert.AreEqual(a.Checksum(), b.Checksum());
        }
    }
}
