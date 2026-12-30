// ReplayHeader.cs
// Defines the structure for replay headers
// Cheap metadata for replay files 

using System;

namespace DFIR.Core.Replay
{
    public static class ReplayResult
    {
        public const byte None = 0; 
        public const byte P1 = 1;
        public const byte P2 = 2;
        public const byte Draw = 3;
    } 

    public sealed class ReplayHeader
    {
        // Format version of the replay header
        public ushort FormatVersion = ReplayCodec.FormatVersion;
        // Simulation version used to create the replay
        public string SimVersion = "";

        public string GameVersion = "";
        // Serialized settings for the replay
        public byte[] SettingsBytes = Array.Empty<byte>();
        // UTC ticks when the replay was created
        public long CreatedUtcTicks;

        public string P1Name = "";
        public string P2Name = "";

        public string Summary = "";

        public int FrameCount;

        public byte Result; 

        public bool IsCompatible(string currentSimVersion) => string.Equals(SimVersion, currentSimVersion, StringComparison.Ordinal);

        public ReplayHeader Clone()
        {
            var h = (ReplayHeader)MemberwiseClone();
            h.SettingsBytes = (byte[])(SettingsBytes ?? Array.Empty<byte>()).Clone();
            return h;
        }
    }
}