// ReplayFile.cs
// File system helpers for ReplayCodec to save and load replay files

using System;
using System.Collections.Generic;
using System.IO;

namespace DFIR.Core.Replay
{
    public sealed class ReplayFileInfo
    {
        public readonly string FilePath;
        public readonly ReplayHeader Header;
        public ReplayFileInfo(string filePath, ReplayHeader header) { FilePath = filePath; Header = header; }
    }

    public static class ReplayFile
    {
        public const string Extension = ReplayCodec.FileExtension;

        public static void Save(ReplayData data, string path)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            byte[] bytes = ReplayCodec.ToBytes(data);
            AtomicFile.WriteAllBytes(path, bytes);
        }

        public static ReplayData Load(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return ReplayCodec.Read(fs);
        }

        public static ReplayHeader ReadHeaderOnly(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024))
                return ReplayCodec.ReadHeader(fs);
        }

        public static List<ReplayFileInfo> ListReplays(string directory)
        {
            var result = new List<ReplayFileInfo>();
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return result;

            string[] files;
            try { files = Directory.GetFiles(directory, "*" + Extension); }
            catch (IOException) { return result; }
            catch (UnauthorizedAccessException) { return result; }

            foreach (string f in files)
            {
                if (!f.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) continue;
                try { result.Add(new ReplayFileInfo(f, ReadHeaderOnly(f))); }
                catch (ReplayFormatException) {}
                catch (IOException) {}
                catch (UnauthorizedAccessException) {}

            }
            result.Sort((a, b) =>
            {
                int c = b.Header.CreatedUtcTicks.CompareTo(a.Header.CreatedUtcTicks);
                return c != 0 ? c : string.CompareOrdinal(a.FilePath, b.FilePath);
            });
            return result;
        }
    }

    public static class ReplayNaming
    {
        public static string FileNameFromTicks(long utcTicks)
        {
            var t = new DateTime(utcTicks, DateTimeKind.Utc);
            return "replay_" + t.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ReplayCodec.FileExtension;
        }

        public static string UniquePath(string directory, long utcTicks)
        {
            string name = FileNameFromTicks(utcTicks);
            string path = Path.Combine(directory, name);
            string stem = Path.GetFileNameWithoutExtension(name);
            for (int i = 2; File.Exists(path); i++)
                path = Path.Combine(directory, stem + "_" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ReplayCodec.FileExtension);
            return path;
        }
    }
}