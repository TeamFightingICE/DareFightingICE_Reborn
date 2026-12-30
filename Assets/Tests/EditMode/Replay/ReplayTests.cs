// ReplayTests.cs
// Tests for the replay system: RLE, codec robustness, recorder misuse, playback,
// seeking, desync detection and file listing.

using System;
using System.IO;
using DFIR.Core;
using DFIR.Core.Replay;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class ReplayRLETests
    {
        [Test]
        public void RLE_RandomInputs_Roundtrip()
        {
            ReplayTestUtil.MakeInputs(5000, 12345u, out var p1, out var p2);
            var runs = InputRLE.Encode(p1, p2);
            Assert.IsTrue(runs.Length < 5000);
            InputRLE.Decode(runs, out var d1, out var d2);
            Assert.AreEqual(p1, d1);
            Assert.AreEqual(p2, d2);
        }

        [Test]
        public void RLE_EveryFrameDifferent_Roundtrip()
        {
            var p1 = new ushort[300];
            var p2 = new ushort[300];
            for (int i = 0; i < 300; i++) { p1[i] = (ushort)i; p2[i] = (ushort)(i * 3); }
            var runs = InputRLE.Encode(p1, p2);
            Assert.AreEqual(300, runs.Length);
            InputRLE.Decode(runs, out var d1, out var d2);
            Assert.AreEqual(p1, d1);
            Assert.AreEqual(p2, d2);
        }

        [Test]
        public void RLE_LongRun_IsSingleRun()
        {
            var p1 = new ushort[100000];
            var p2 = new ushort[100000];
            for (int i = 0; i < p1.Length; i++) { p1[i] = 5; p2[i] = 9; }
            var runs = InputRLE.Encode(p1, p2);
            Assert.AreEqual(1, runs.Length);
            Assert.AreEqual(100000, runs[0].Count);
            InputRLE.Decode(runs, out var d1, out var d2);
            Assert.AreEqual(p1, d1);
            Assert.AreEqual(p2, d2);
        }

        [Test]
        public void RLE_Empty()
        {
            var runs = InputRLE.Encode(new ushort[0], new ushort[0]);
            Assert.AreEqual(0, runs.Length);
        }

        [Test]
        public void ReplayData_GetInput_MatchesRecordedInputs()
        {
            ReplayTestUtil.MakeInputs(1000, 7u, out var p1, out var p2);
            var data = ReplayTestUtil.Record(1000, 7u);
            for (int f = 0; f < 1000; f++)
            {
                data.GetInput(f, out ushort a, out ushort b);
                Assert.AreEqual(p1[f], a);
                Assert.AreEqual(p2[f], b);
            }
        }
    }

    public class ReplayRecorderTests
    {
        [Test]
        public void Recorder_Gap_Throws()
        {
            var r = new ReplayRecorder();
            r.Begin("v", null, 0, "a", "b");
            r.RecordFrame(0, 1, 2, 3);
            Assert.Throws<InvalidOperationException>(() => r.RecordFrame(2, 1, 2, 3));
        }

        [Test]
        public void Recorder_OutOfOrderOrDuplicate_Throws()
        {
            var r = new ReplayRecorder();
            r.Begin("v", null, 0, "a", "b");
            r.RecordFrame(0, 1, 2, 3);
            r.RecordFrame(1, 1, 2, 3);
            Assert.Throws<InvalidOperationException>(() => r.RecordFrame(1, 1, 2, 3));
            Assert.Throws<InvalidOperationException>(() => r.RecordFrame(0, 1, 2, 3));
        }

        [Test]
        public void Recorder_FirstFrameNotZero_Throws()
        {
            var r = new ReplayRecorder();
            r.Begin("v", null, 0, "a", "b");
            Assert.Throws<InvalidOperationException>(() => r.RecordFrame(1, 0, 0, 0));
        }

        [Test]
        public void Recorder_WithoutBegin_Throws()
        {
            var r = new ReplayRecorder();
            Assert.Throws<InvalidOperationException>(() => r.RecordFrame(0, 0, 0, 0));
            Assert.Throws<InvalidOperationException>(() => r.Finish(0, ""));
        }

        [Test]
        public void Recorder_AfterFinish_Throws()
        {
            var r = new ReplayRecorder();
            r.Begin("v", null, 0, "a", "b");
            r.RecordFrame(0, 0, 0, 0);
            r.Finish(ReplayResult.Draw, "x");
            Assert.Throws<InvalidOperationException>(() => r.RecordFrame(1, 0, 0, 0));
        }

        [Test]
        public void Recorder_Checkpoints_Every60AndFinal()
        {
            var data = ReplayTestUtil.Record(250, 1u);
            Assert.AreEqual(250, data.FrameCount);
            Assert.AreEqual(6, data.CheckpointCount); // 0,60,120,180,240,249
            Assert.AreEqual(0, data.GetCheckpointFrame(0));
            Assert.AreEqual(240, data.GetCheckpointFrame(4));
            Assert.AreEqual(249, data.GetCheckpointFrame(5));
            uint c;
            Assert.IsTrue(data.TryGetChecksum(249, out c));
            Assert.IsFalse(data.TryGetChecksum(61, out c));
            var h = data.Header;
            Assert.AreEqual("toy-1", h.SimVersion);
            Assert.AreEqual("Alice", h.P1Name);
            Assert.AreEqual("Bob", h.P2Name);
            Assert.AreEqual(ReplayResult.P1, h.Result);
            Assert.AreEqual("P1 2 - 1 P2", h.Summary);
            Assert.AreEqual(250, h.FrameCount);
        }

        [Test]
        public void Recorder_ChecksumMatchesFrameConvention()
        {
            // checksum for frame f == state checksum after the step consuming frame f
            ReplayTestUtil.MakeInputs(130, 3u, out var p1, out var p2);
            var g = new ReplayToyGame();
            var data = ReplayTestUtil.Record(130, 3u);
            for (int f = 0; f < 130; f++)
            {
                g.Step(p1[f], p2[f]);
                uint c;
                if (data.TryGetChecksum(f, out c)) Assert.AreEqual(g.Checksum(), c, "frame " + f);
            }
        }

        [Test]
        public void ReplayData_HeaderIsCopied()
        {
            var data = ReplayTestUtil.Record(10, 1u);
            data.Header.P1Name = "Mallory";
            data.SettingsBytes[0] = 99;
            Assert.AreEqual("Alice", data.Header.P1Name);
            Assert.AreEqual(0, data.SettingsBytes[0]);
        }
    }

    public class ReplayCodecTests
    {
        [Test]
        public void Codec_Roundtrip_ByteEqual()
        {
            var data = ReplayTestUtil.Record(3000, 99u);
            byte[] bytes = ReplayCodec.ToBytes(data);
            var back = ReplayCodec.FromBytes(bytes);
            Assert.AreEqual(bytes, ReplayCodec.ToBytes(back));

            var h = back.Header;
            Assert.AreEqual(ReplayCodec.FormatVersion, h.FormatVersion);
            Assert.AreEqual("toy-1", h.SimVersion);
            Assert.AreEqual(new byte[] { 0 }, h.SettingsBytes);
            Assert.AreEqual(638000000000000000L, h.CreatedUtcTicks);
            Assert.AreEqual("Alice", h.P1Name);
            Assert.AreEqual("Bob", h.P2Name);
            Assert.AreEqual("P1 2 - 1 P2", h.Summary);
            Assert.AreEqual(3000, h.FrameCount);
            Assert.AreEqual(ReplayResult.P1, h.Result);
            Assert.AreEqual(data.CheckpointCount, back.CheckpointCount);
            data.GetAllInputs(out var a1, out var a2);
            back.GetAllInputs(out var b1, out var b2);
            Assert.AreEqual(a1, b1);
            Assert.AreEqual(a2, b2);
        }

        [Test]
        public void Codec_StreamRoundtrip_And_UnicodeNames()
        {
            var rec = new ReplayRecorder();
            rec.Begin("sim-ü", new byte[] { 1, 2, 3 }, 42, "Ryū", "Ken");
            for (int f = 0; f < 70; f++) rec.RecordFrame(f, (ushort)(f / 10), 0, (uint)f);
            var data = rec.Finish(ReplayResult.Draw, "1 - 1 (draw)");
            var ms = new MemoryStream();
            ReplayCodec.Write(data, ms);
            ms.Position = 0;
            var back = ReplayCodec.Read(ms);
            Assert.AreEqual("Ryū", back.Header.P1Name);
            Assert.AreEqual("sim-ü", back.SimVersion);
            Assert.AreEqual(new byte[] { 1, 2, 3 }, back.SettingsBytes);
            Assert.AreEqual(ReplayResult.Draw, back.Header.Result);
        }

        [Test]
        public void Codec_EmptyReplay_Roundtrip()
        {
            var rec = new ReplayRecorder();
            rec.Begin("v", null, 0, null, null);
            var data = rec.Finish(ReplayResult.None, null);
            var back = ReplayCodec.FromBytes(ReplayCodec.ToBytes(data));
            Assert.AreEqual(0, back.FrameCount);
            Assert.AreEqual(0, back.CheckpointCount);
        }

        /// <summary>M-PRED-6: the writer refuses what the reader would refuse, so no saved replay is unreadable.</summary>
        [Test]
        public void Codec_DoesNotWriteWhatItCannotRead()
        {
            var badTicks = new ReplayRecorder();
            badTicks.Begin("v", null, -1, null, null);
            Assert.Throws<System.ArgumentException>(() => ReplayCodec.ToBytes(badTicks.Finish(ReplayResult.None, null)));

            var badResult = new ReplayRecorder();
            badResult.Begin("v", null, 0, null, null);
            Assert.Throws<System.ArgumentException>(() => ReplayCodec.ToBytes(badResult.Finish(9, null)));

            Assert.Throws<System.ArgumentNullException>(() => InputRLE.Decode(null, out _, out _));
            Assert.Throws<System.ArgumentException>(() => InputRLE.Decode(new[] { new InputRun(0, 0, ReplayCodec.MaxFrames), new InputRun(1, 0, 1) }, out _, out _));
        }

        [Test]
        public void Codec_EveryTruncation_ThrowsFormatException()
        {
            byte[] bytes = ReplayCodec.ToBytes(ReplayTestUtil.Record(200, 5u));
            for (int len = 0; len < bytes.Length; len++)
            {
                var cut = new byte[len];
                Array.Copy(bytes, cut, len);
                Assert.Throws<ReplayFormatException>(() => ReplayCodec.FromBytes(cut), "length " + len);
            }
        }

        [Test]
        public void Codec_EveryByteFlip_ThrowsFormatException()
        {
            byte[] bytes = ReplayCodec.ToBytes(ReplayTestUtil.Record(200, 5u));
            for (int i = 0; i < bytes.Length; i++)
            {
                var bad = (byte[])bytes.Clone();
                bad[i] ^= 0x5A;
                Assert.Throws<ReplayFormatException>(() => ReplayCodec.FromBytes(bad), "byte " + i);
            }
        }

        [Test]
        public void Codec_ExtraBytesAfterReplay_Ignored()
        {

            byte[] bytes = ReplayCodec.ToBytes(ReplayTestUtil.Record(10, 5u));
            Assert.IsNotNull(ReplayCodec.FromBytes(bytes));
            var longer = new byte[bytes.Length + 7];
            Array.Copy(bytes, longer, bytes.Length);
            // Extra bytes after the payload are simply not read from a stream; FromBytes still succeeds.
            Assert.IsNotNull(ReplayCodec.FromBytes(longer));
        }

        [Test]
        public void Codec_RandomGarbage_ThrowsFormatException()
        {
            uint s = 777u;
            for (int t = 0; t < 200; t++)
            {
                int len = (int)(s % 300);
                var junk = new byte[len];
                for (int i = 0; i < len; i++) { s = ReplayTestUtil.Next(s); junk[i] = (byte)s; }
                if (len >= 4 && t % 2 == 0) { junk[0] = (byte)'D'; junk[1] = (byte)'F'; junk[2] = (byte)'R'; junk[3] = (byte)'P'; }
                if (len >= 6 && t % 4 == 0) { junk[4] = (byte)ReplayCodec.FormatVersion; junk[5] = 0; }
                s = ReplayTestUtil.Next(s);
                Assert.Throws<ReplayFormatException>(() => ReplayCodec.FromBytes(junk), "trial " + t);
            }
        }

        [Test]
        public void Codec_HugeLengthField_ThrowsWithoutAllocating()
        {
            var bytes = new byte[] { (byte)'D', (byte)'F', (byte)'R', (byte)'P', (byte)ReplayCodec.FormatVersion, 0, 0xFF, 0xFF, 0xFF, 0x7F };
            Assert.Throws<ReplayFormatException>(() => ReplayCodec.FromBytes(bytes));
        }

        [Test]
        public void Codec_VarintPast32Bits_ThrowsInsteadOfTruncating()
        {
            byte[] good = ReplayCodec.ToBytes(ReplayTestUtil.Record(1, 5u));
            int headeRLEn = BitConverter.ToInt32(good, 6);
            int payloadAt = 6 + 4 + headeRLEn + 4 + 4;
            int payloadLen = BitConverter.ToInt32(good, payloadAt - 4);
            Assert.AreEqual(0x01, good[payloadAt + 4], "one run of 1 frame: varint 01");
            // The same run length 1, with bits 32+ set in a 5th byte: the old reader dropped them and read 1.
            var payload = new MemoryStream();
            payload.Write(good, payloadAt, 4);
            payload.Write(new byte[] { 0x81, 0x80, 0x80, 0x80, 0x10 }, 0, 5);
            payload.Write(good, payloadAt + 5, payloadLen - 5);
            byte[] pl = payload.ToArray();
            var file = new MemoryStream();
            file.Write(good, 0, payloadAt - 4);
            file.Write(BitConverter.GetBytes(pl.Length), 0, 4);
            file.Write(pl, 0, pl.Length);
            file.Write(BitConverter.GetBytes(StateHash.Fnv1a(pl)), 0, 4);
            var ex = Assert.Throws<ReplayFormatException>(() => ReplayCodec.FromBytes(file.ToArray()));
            StringAssert.Contains("VarUInt", ex.Message);
        }

        [Test]
        public void Codec_BadMagic_Throws()
        {
            byte[] bytes = ReplayCodec.ToBytes(ReplayTestUtil.Record(10, 5u));
            bytes[0] = (byte)'X';
            var ex = Assert.Throws<ReplayFormatException>(() => ReplayCodec.FromBytes(bytes));
            Assert.IsTrue(ex.Message.Contains("magic"));
        }

        [Test]
        public void Codec_WrongVersion_Throws()
        {
            byte[] bytes = ReplayCodec.ToBytes(ReplayTestUtil.Record(10, 5u));
            bytes[4] = (byte)(ReplayCodec.FormatVersion + 1);
            var ex = Assert.Throws<ReplayFormatException>(() => ReplayCodec.FromBytes(bytes));
            Assert.IsTrue(ex.Message.Contains("version"));
        }

        [Test]
        public void Header_SimVersionCompatibility()
        {
            var h = ReplayTestUtil.Record(10, 5u).Header;
            Assert.IsTrue(h.IsCompatible("toy-1"));
            Assert.IsFalse(h.IsCompatible("toy-2"));
        }

        [Test]
        public void Format1Replays_StillLoad_WithTheirVersionAsGameVersion()
        {
            var data = ReplayTestUtil.Record(500, 21u, gameVersion: "0.9.0");
            byte[] v1 = ReplayCodec.ToBytes(data, 1);
            Assert.AreEqual(1, v1[4]);
            var back = ReplayCodec.FromBytes(v1);
            Assert.AreEqual(1, back.Header.FormatVersion);
            Assert.AreEqual("toy-1", back.Header.SimVersion);
            Assert.AreEqual("toy-1", back.Header.GameVersion, "format 1 had no game version: it was the sim version");
            var v2 = ReplayCodec.FromBytes(ReplayCodec.ToBytes(data));
            Assert.AreEqual("0.9.0", v2.Header.GameVersion);
            Assert.AreEqual(500, back.FrameCount);
            var player = new ReplayPlayer(back, ReplayToyGame.FromSettings);
            while (player.StepForward()) { }
            Assert.IsFalse(player.DesyncDetected);
        }
    }

    public class ReplayPlayerTests
    {
        [Test]
        public void Player_FullPlayback_MatchesOriginalRun()
        {
            ReplayTestUtil.MakeInputs(2500, 11u, out var p1, out var p2);
            var original = new ReplayToyGame();
            for (int f = 0; f < 2500; f++) original.Step(p1[f], p2[f]);

            var data = ReplayTestUtil.Record(2500, 11u);
            var player = new ReplayPlayer(data, ReplayToyGame.FromSettings);
            int steps = 0;
            while (player.StepForward()) steps++;
            Assert.AreEqual(2500, steps);
            Assert.IsTrue(player.IsAtEnd);
            Assert.AreEqual(2500, player.Frame);
            Assert.AreEqual(2500, player.Game.Frame);
            Assert.IsFalse(player.DesyncDetected);
            Assert.AreEqual(-1, player.FirstDesyncFrame);
            Assert.AreEqual(original.Checksum(), player.Game.Checksum());
            Assert.IsFalse(player.StepForward());
        }

        [Test]
        public void Player_PlaybackAfterFileRoundtrip_NoDesync()
        {
            var data = ReplayCodec.FromBytes(ReplayCodec.ToBytes(ReplayTestUtil.Record(1000, 13u)));
            var player = new ReplayPlayer(data, ReplayToyGame.FromSettings, "toy-1");
            while (player.StepForward()) { }
            Assert.IsFalse(player.DesyncDetected);
        }

        [Test]
        public void Player_WrongSimVersion_Throws()
        {
            var data = ReplayTestUtil.Record(10, 13u);
            Assert.Throws<InvalidOperationException>(() => new ReplayPlayer(data, ReplayToyGame.FromSettings, "toy-2"));
        }

        static uint FreshChecksumAt(ReplayData data, int frame)
        {
            var g = new ReplayToyGame();
            for (int f = 0; f < frame; f++)
            {
                data.GetInput(f, out ushort a, out ushort b);
                g.Step(a, b);
            }
            return g.Checksum();
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(119)]
        [TestCase(120)]
        [TestCase(121)]
        [TestCase(777)]
        [TestCase(1500)]
        public void Player_SeekBackward_EqualsFreshRun(int target)
        {
            var data = ReplayTestUtil.Record(1500, 17u);
            var player = new ReplayPlayer(data, ReplayToyGame.FromSettings);
            while (player.StepForward()) { }
            player.SeekTo(target);
            Assert.AreEqual(target, player.Frame);
            Assert.AreEqual(target, player.Game.Frame);
            Assert.AreEqual(FreshChecksumAt(data, target), player.Game.Checksum());
            Assert.IsFalse(player.DesyncDetected);
        }

        [Test]
        public void Player_SeekForwardAndBackRandomly_EqualsFreshRun()
        {
            var data = ReplayTestUtil.Record(1300, 19u);
            var player = new ReplayPlayer(data, ReplayToyGame.FromSettings);
            int[] targets = { 500, 250, 1300, 0, 1299, 361, 360, 359, 900, 5, 2000, -4 };
            foreach (int t in targets)
            {
                player.SeekTo(t);
                int expected = Math.Max(0, Math.Min(1300, t));
                Assert.AreEqual(expected, player.Frame);
                Assert.AreEqual(FreshChecksumAt(data, expected), player.Game.Checksum(), "target " + t);
            }
            Assert.IsFalse(player.DesyncDetected);
        }

        [Test]
        public void Player_KeyframesCachedWhilePassing()
        {
            var data = ReplayTestUtil.Record(600, 23u);
            var player = new ReplayPlayer(data, ReplayToyGame.FromSettings);
            Assert.AreEqual(1, player.KeyFrameCount);
            player.SeekTo(600);
            Assert.AreEqual(6, player.KeyFrameCount); // 0,120,240,360,480,600
            player.SeekTo(10);
            player.SeekTo(600);
            Assert.AreEqual(6, player.KeyFrameCount);
        }

        [Test]
        public void Player_Restart_ReturnsToStart()
        {
            var data = ReplayTestUtil.Record(400, 29u);
            var player = new ReplayPlayer(data, ReplayToyGame.FromSettings);
            uint start = player.Game.Checksum();
            while (player.StepForward()) { }
            player.Restart();
            Assert.AreEqual(0, player.Frame);
            Assert.AreEqual(start, player.Game.Checksum());
            Assert.IsFalse(player.IsAtEnd);
        }

        [Test]
        public void Player_DifferentRule_DetectsDesyncAtFirstCheckpointAfterDivergence()
        {
            var data = ReplayTestUtil.Record(1000, 31u); // rule 0
            // Play it with rule 3, which diverges while stepping frame 500.
            var player = new ReplayPlayer(data, s => new ReplayToyGame(3));
            player.SeekTo(499);
            Assert.IsFalse(player.DesyncDetected);
            while (player.StepForward()) { }
            Assert.IsTrue(player.DesyncDetected);
            Assert.AreEqual(540, player.FirstDesyncFrame);
            Assert.AreEqual(1000, player.Frame);
        }

        [Test]
        public void Player_DoesNotMutateReplayData()
        {
            var data = ReplayTestUtil.Record(500, 37u);
            byte[] before = ReplayCodec.ToBytes(data);
            var player = new ReplayPlayer(data, ReplayToyGame.FromSettings);
            while (player.StepForward()) { }
            player.SeekTo(100);
            player.Restart();
            Assert.AreEqual(before, ReplayCodec.ToBytes(data));
        }

        [Test]
        public void Player_EmptyReplay_IsAtEnd()
        {
            var rec = new ReplayRecorder();
            rec.Begin("toy-1", new byte[] { 0 }, 0, "a", "b");
            var player = new ReplayPlayer(rec.Finish(0, ""), ReplayToyGame.FromSettings);
            Assert.IsTrue(player.IsAtEnd);
            Assert.IsFalse(player.StepForward());
        }
    }

    public class ReplayFileTests
    {
        string dir;

        [SetUp]
        public void SetUp()
        {
            dir = Path.Combine(Path.GetTempPath(), "dfir_replay_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        [Test]
        public void File_SaveLoad_Roundtrip()
        {
            var data = ReplayTestUtil.Record(800, 41u);
            string path = Path.Combine(dir, "sub", "a" + ReplayFile.Extension);
            ReplayFile.Save(data, path);
            var back = ReplayFile.Load(path);
            Assert.AreEqual(ReplayCodec.ToBytes(data), ReplayCodec.ToBytes(back));
            Assert.IsFalse(File.Exists(path + ".tmp"));
            ReplayFile.Save(data, path); // overwrite works
            Assert.AreEqual(ReplayCodec.ToBytes(data), File.ReadAllBytes(path));
        }

        [Test]
        public void File_ReadHeaderOnly_CorrectEvenIfPayloadCorrupt()
        {
            var data = ReplayTestUtil.Record(800, 43u);
            string path = Path.Combine(dir, "h" + ReplayFile.Extension);
            ReplayFile.Save(data, path);
            // Corrupt the last byte (payload hash): full load fails, header read still works
            byte[] bytes = File.ReadAllBytes(path);
            bytes[bytes.Length - 1] ^= 0xFF;
            File.WriteAllBytes(path, bytes);
            Assert.Throws<ReplayFormatException>(() => ReplayFile.Load(path));
            var h = ReplayFile.ReadHeaderOnly(path);
            Assert.AreEqual("Alice", h.P1Name);
            Assert.AreEqual(800, h.FrameCount);
            Assert.AreEqual("P1 2 - 1 P2", h.Summary);
        }

        [Test]
        public void File_ReadHeaderOnly_TruncatedFile_Throws()
        {
            string path = Path.Combine(dir, "t" + ReplayFile.Extension);
            File.WriteAllBytes(path, new byte[] { (byte)'D', (byte)'F' });
            Assert.Throws<ReplayFormatException>(() => ReplayFile.ReadHeaderOnly(path));
            Assert.Throws<ReplayFormatException>(() => ReplayFile.Load(path));
        }

        [Test]
        public void File_ListReplays_NewestFirst_SkipsJunk()
        {
            long baseTicks = new DateTime(2026, 10, 2, 12, 0, 0, DateTimeKind.Utc).Ticks;
            long[] ticks = { baseTicks + 2, baseTicks, baseTicks + 5, baseTicks + 1 };
            for (int i = 0; i < ticks.Length; i++)
                ReplayFile.Save(ReplayTestUtil.Record(30 + i, (uint)(i + 1), 0, ticks[i]), Path.Combine(dir, "r" + i + ReplayFile.Extension));
            File.WriteAllBytes(Path.Combine(dir, "junk" + ReplayFile.Extension), new byte[] { 1, 2, 3 });
            File.WriteAllText(Path.Combine(dir, "notes.txt"), "hello");
            File.WriteAllBytes(Path.Combine(dir, "x.dfreplayold"), ReplayCodec.ToBytes(ReplayTestUtil.Record(5, 1u)));

            var list = ReplayFile.ListReplays(dir);
            Assert.AreEqual(4, list.Count);
            Assert.AreEqual(baseTicks + 5, list[0].Header.CreatedUtcTicks);
            Assert.AreEqual(baseTicks + 2, list[1].Header.CreatedUtcTicks);
            Assert.AreEqual(baseTicks + 1, list[2].Header.CreatedUtcTicks);
            Assert.AreEqual(baseTicks, list[3].Header.CreatedUtcTicks);
            Assert.IsTrue(list[0].FilePath.EndsWith("r2" + ReplayFile.Extension));
        }

        [Test]
        public void File_ListReplays_MissingDirectory_Empty()
        {
            Assert.AreEqual(0, ReplayFile.ListReplays(Path.Combine(dir, "nope")).Count);
        }

        [Test]
        public void Naming_FromTicks()
        {
            long t = new DateTime(2026, 10, 2, 15, 30, 45, DateTimeKind.Utc).Ticks;
            Assert.AreEqual("replay_20261002_153045.dfireplay", ReplayNaming.FileNameFromTicks(t));
            string p1 = ReplayNaming.UniquePath(dir, t);
            File.WriteAllBytes(p1, new byte[0]);
            string p2 = ReplayNaming.UniquePath(dir, t);
            Assert.AreNotEqual(p1, p2);
            Assert.IsTrue(p2.EndsWith("replay_20261002_153045_2.dfireplay"));
        }
    }
}
