// ReplayCodec.cs
// Binary serialization of ReplayData to and from a stream

// Layout:
// "DFRP" -  4 byte magic header for replay files
// formatVersion u16
// headerLength i32
// payloadLength i32
// Header - simVersion str, gameVersion str, settingsBytes byte[], createdUtcTicks i64, p1Name str, p2Name str, summary str, frameCount i32, result u8
// Payload - runCount i32, runs (variant count), checkpointCount i32, checkpoints(i32 frame, u32 checksum)
// Header is self contained and can be read independently of the payload


using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DFIR.Core.Replay
{
    public static class ReplayCodec
    {
        public const ushort FormatVersion = 2;
        public const string FileExtension = ".dfireplay";

        static readonly byte[] Magic = { (byte)'D', (byte)'F', (byte)'R', (byte)'P' };

        public const int MaxHeaderBytes = 256 * 1024;
        public const int MaxPayloadBytes = 64 * 1024 * 1024;
        public const int MaxStringBytes = 4096;
        public const int MaxSettingsBytes = 128 * 1024;
        public const int MaxFrames = 60 * 60 * 60 * 6;

        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        // Writing

        public static void Write(ReplayData replayData, Stream stream)
        {
            if (replayData == null) throw new ArgumentNullException(nameof(replayData));
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            byte[] bytes = ToBytes(replayData);
            stream.Write(bytes, 0, bytes.Length);
        }

        public static byte[] ToBytes(ReplayData replayData) => ToBytes(replayData, FormatVersion);

        public static byte[] ToBytes(ReplayData replayData, ushort formatVersion)
        {
            if (replayData == null) throw new ArgumentNullException(nameof(replayData));
            if (formatVersion < 1) throw new ArgumentException($"Unsupported format version: {formatVersion}", nameof(formatVersion));
            byte[] header = EncodeHeader(replayData.Header, formatVersion);
            byte[] payload = EncodePayload(replayData);
            if (payload.Length > MaxPayloadBytes) throw new ArgumentException($"Payload exceeds maximum allowed size: {payload.Length}", nameof(replayData));

            var ms = new MemoryStream(header.Length + payload.Length + 32);
            var w = new BinaryWriter(ms);
            w.Write(Magic);
            w.Write(formatVersion);
            w.Write(header.Length);
            w.Write(header);
            w.Write(StateHash.Fnv1a(header));
            w.Write(payload.Length);
            w.Write(payload);
            w.Write(StateHash.Fnv1a(payload));
            w.Flush();
            return ms.ToArray();

        }

        static byte[] EncodeHeader(ReplayHeader header, ushort formatVersion)
        {
            if (header.FrameCount < 0 || header.FrameCount > MaxFrames) throw new ArgumentException($"Invalid frame count: {header.FrameCount}", nameof(header));
            if (header.Result > ReplayResult.Draw) throw new ArgumentException($"Invalid result code: {header.Result}", nameof(header));
            if (!ValidTicks(header.CreatedUtcTicks)) throw new ArgumentException("Replay creation timestamp is invalid", nameof(header));

            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            WriteString(w, header.SimVersion);
            if (formatVersion >= 2) WriteString(w, header.GameVersion);
            byte[] settings = header.SettingsBytes ?? Array.Empty<byte>();
            if (settings.Length > MaxSettingsBytes) throw new ArgumentException($"Settings exceed maximum allowed size: {settings.Length}", nameof(header));
            w.Write(settings.Length);
            w.Write(settings);
            w.Write(header.CreatedUtcTicks);
            WriteString(w, header.P1Name);
            WriteString(w, header.P2Name);
            WriteString(w, header.Summary);
            w.Write(header.FrameCount);
            w.Write(header.Result);
            w.Flush();
            if (ms.Length > MaxHeaderBytes) throw new ArgumentException($"Header exceeds maximum allowed size: {ms.Length}", nameof(header));
            return ms.ToArray();
        }

        static byte[] EncodePayload(ReplayData replayData)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            var runs = replayData.Runs;
            w.Write(runs.Count);
            for (int i = 0; i < runs.Count; i++)
            {
                WriteVarUInt(w, (uint)runs[i].Count);
                w.Write(runs[i].P1);
                w.Write(runs[i].P2);
            }
            w.Write(replayData.CheckpointCount);
            for (int i = 0; i < replayData.CheckpointCount; i++)
            {
                w.Write(replayData.GetCheckpointFrame(i));
                w.Write(replayData.GetCheckpointChecksum(i));
            }
            w.Flush();
            return ms.ToArray();
        }

        static bool ValidTicks(long ticks) => ticks >= 0 && ticks <= DateTime.MaxValue.Ticks;

        static void WriteString(BinaryWriter w, string value)
        {
            byte[] bytes = Utf8.GetBytes(value ?? "");
            if (bytes.Length > MaxStringBytes) throw new ArgumentException($"String exceeds maximum allowed size: {bytes.Length}", nameof(value));
            w.Write(bytes.Length);
            w.Write(bytes);
        }

        static void WriteVarUInt(BinaryWriter w, uint value)
        {
            while (value >= 0x80) { w.Write((byte)(value | 0x80)); value >>= 7; }
            w.Write((byte)value);
        }

        // Reads a full replay
        public static ReplayData Read(Stream stream)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            ReplayHeader header = ReadHeaderInternal(stream);
            byte[] payload = ReadBlock(stream, MaxPayloadBytes, "payload");
            return DecodePayload(header, payload);
        }

        public static ReplayHeader ReadHeader(Stream stream)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            return ReadHeaderInternal(stream);
        }

        public static ReplayData FromBytes(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            using (var ms = new MemoryStream(data)) return Read(ms);
        }

        static ReplayHeader ReadHeaderInternal(Stream stream)
        {
            byte[] prefix = ReadExactly(stream, 6, "file prefix");
            for (int i = 0; i < 4; i++)
                if (prefix[i] != Magic[i]) throw new ReplayFormatException("Invalid file magic.");
            ushort version = (ushort)(prefix[4] | (prefix[5] << 8));
            if (version < 1 || version > FormatVersion)
                throw new ReplayFormatException($"Unsupported replay format version: {version}.");
            byte[] headerBytes = ReadBlock(stream, MaxHeaderBytes, "header");
            var r = new SpanReader(headerBytes, "header");
            var h = new ReplayHeader();
            h.FormatVersion = version;
            h.SimVersion = r.ReadString(MaxStringBytes);
            h.GameVersion = version >= 2 ? r.ReadString(MaxStringBytes) : h.SimVersion;
            int settingsLen = r.ReadInt32();
            if (settingsLen < 0 || settingsLen > MaxSettingsBytes) throw new ReplayFormatException($"Invalid settings length: {settingsLen}.");
            h.SettingsBytes = r.ReadBytes(settingsLen);
            h.CreatedUtcTicks = r.ReadInt64();
            if (!ValidTicks(h.CreatedUtcTicks)) throw new ReplayFormatException($"Invalid created UTC ticks: {h.CreatedUtcTicks}.");
            h.P1Name = r.ReadString(MaxStringBytes);
            h.P2Name = r.ReadString(MaxStringBytes);
            h.Summary = r.ReadString(MaxStringBytes);
            h.FrameCount = r.ReadInt32();
            if (h.FrameCount < 0 || h.FrameCount > MaxFrames) throw new ReplayFormatException($"Invalid frame count: {h.FrameCount}.");
            h.Result = r.ReadByte();
            if (h.Result > ReplayResult.Draw) throw new ReplayFormatException($"Invalid result code: {h.Result}.");
            r.ExpectEnd();
            return h;
        }

        static ReplayData DecodePayload(ReplayHeader header, byte[] payload)
        {
            var r = new SpanReader(payload, "payload");
            int runCount = r.ReadInt32();

            if (runCount < 0 || runCount > header.FrameCount || (long)runCount * 5 > r.Remaining) throw new ReplayFormatException($"Invalid run count: {runCount}.");
            var runs = new InputRun[runCount];
            long total = 0;
            for (int i = 0; i < runCount; i++)
            {
                uint count = r.ReadVarUInt();
                if (count == 0 || count > (uint)MaxFrames) throw new ReplayFormatException($"Invalid input run count: {count}.");
                ushort p1 = r.ReadUInt16();
                ushort p2 = r.ReadUInt16();
                total += count;
                if (total > header.FrameCount) throw new ReplayFormatException($"Total input run count exceeds frame count: {total}.");
                runs[i] = new InputRun(p1, p2, (int)count);
            }
            if (total != header.FrameCount) throw new ReplayFormatException($"Total input run count does not match header frame count: {total}.");
            int cpCount = r.ReadInt32();
            if (cpCount < 0 || cpCount > header.FrameCount || (long)cpCount * 8 > r.Remaining) throw new ReplayFormatException($"Invalid checkpoint count: {cpCount}.");
            var frames = new int[cpCount];
            var sums = new uint[cpCount];
            for (int i = 0; i < cpCount; i++)
            {
                frames[i] = r.ReadInt32();
                sums[i] = r.ReadUInt32();
                if (frames[i] < 0 || frames[i] >= header.FrameCount) throw new ReplayFormatException($"Invalid checkpoint frame: {frames[i]}.");
            }
            r.ExpectEnd();
            try { return new ReplayData(header, runs, frames, sums); }
            catch (Exception ex) { throw new ReplayFormatException("Failed to decode replay payload.", ex); }
        }

        static byte[] ReadBlock(Stream stream, int maxLen, string section)
        {
            byte[] lenBytes = ReadExactly(stream, 4, section + " length");
            int len = BitConverter.ToInt32(lenBytes, 0);
            if (len < 0 || len > maxLen) throw new ReplayFormatException($"Invalid {section} length: {len}.");
            if (stream.CanSeek && len > stream.Length - stream.Position) throw new ReplayFormatException($"Invalid {section} length: {len}.");
            byte[] data = ReadExactly(stream, len, section);
            byte[] hashBytes = ReadExactly(stream, 4, section + " checksum");
            uint stored = (uint)BitConverter.ToInt32(hashBytes, 0);
            if (stored != StateHash.Fnv1a(data)) throw new ReplayFormatException($"Replay {section} is corrupt or has an invalid checksum.");
            return data;
        }

        static byte[] ReadExactly(Stream stream, int count, string section)
        {
            byte[] buffer = new byte[count];
            int read = 0;
            try
            {
                while (read < count)
                {
                    int r = stream.Read(buffer, read, count - read);
                    if (r <= 0) throw new ReplayFormatException($"Unexpected end of stream while reading {section}.");
                    read += r;
                }
            }
            catch (Exception ex) { throw new ReplayFormatException($"Failed to read {section}.", ex); }
            return buffer;
        }

        static class BitConverterLE
        {
            public static int ToInt32(byte[] bytes, int o) => bytes[o] | (bytes[o + 1] << 8) | (bytes[o + 2] << 16) | (bytes[o + 3] << 24);
        }

        sealed class SpanReader
        {
            readonly byte[] buffer;
            readonly string section;
            int pos;

            public SpanReader(byte[] buffer, string section) { this.buffer = buffer; this.section = section; this.pos = 0; }

            public int Remaining => buffer.Length - pos;

            void Need(int n) { if (Remaining < n) throw new ReplayFormatException($"Unexpected end of {section}."); }

            public byte ReadByte() { Need(1); return buffer[pos++]; }
            public ushort ReadUInt16() { Need(2); ushort value = (ushort)(buffer[pos] | (buffer[pos + 1] << 8)); pos += 2; return value; }
            public int ReadInt32() { Need(4); int value = BitConverterLE.ToInt32(buffer, pos); pos += 4; return value; }
            public uint ReadUInt32() => (uint)ReadInt32();
            public long ReadInt64() { uint lo = ReadUInt32(); uint hi = ReadUInt32(); return ((long)hi << 32) | lo; }

            public byte[] ReadBytes(int count)
            {
                Need(count);
                byte[] result = new byte[count];
                Buffer.BlockCopy(buffer, pos, result, 0, count);
                pos += count;
                return result;
            }

            public string ReadString(int maxBytes)
            {
                int len = ReadInt32();
                if (len < 0 || len > maxBytes) throw new ReplayFormatException($"Invalid string length {len} in {section}.");
                Need(len);
                string s;
                try { s = Utf8.GetString(buffer, pos, len); }
                catch (Exception ex) { throw new ReplayFormatException($"Failed to read string in {section}.", ex); }
                pos += len;
                return s;
            }

            public uint ReadVarUInt()
            {
                uint result = 0;
                for (int shift = 0; shift < 35; shift += 7)
                {
                    byte b = ReadByte();
                    if (shift == 28 && (b & 0xF0) != 0) throw new ReplayFormatException($"VarUInt too large in {section}.");
                    result |= (uint)(b & 0x7F) << shift;
                    if ((b & 0x80) == 0) return result;
                }
                throw new ReplayFormatException($"VarUInt too large in {section}.");
            }

            public void ExpectEnd()
            {
                if (pos != buffer.Length) throw new ReplayFormatException($"Expected end of {section}.");
            }

        }

    }

}
