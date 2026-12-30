// MatchSettings.cs
// Everything required to create the start of a match

using System;

namespace DFIR.Core.Sim
{
    public sealed class MatchSettings
    {
        // Format 3 adds the Training Byte
        const byte FormatVersion = 2, TrainingFormatVersion = 3;
        const int ByteLength = 1 + 5 *4, TrainingByteLength = ByteLength + 1; 

        // Deterministic seeding
        public int Seed; 
        public int P1Character = Characters.Zen;
        public int P2Character = Characters.Zen;
        public int StartHealth;
        public int StartMeter;
        // Initiates training mode with no timer and no round end
        // Sandbox for players to test controls and moves on a character
        // Dummy character is Zen and refills health when the combo is over
        public bool Training; 

        public MatchSettings() {}

        public MatchSettings(int seed, int p1Character = Characters.Zen, int p2Character = Characters.Zen, int startHealth = 0, int startMeter = 0)
        {
            Seed = seed; P1Character = p1Character; P2Character = p2Character; StartHealth = startHealth; StartMeter = startMeter;
        }

        public int EffectiveStartHealth => StartHealth > 0 ? StartHealth : SimConstants.MaxHealth;

        public MatchSettings Clone() => new MatchSettings(Seed, P1Character, P2Character, StartHealth, StartMeter) { Training = Training };

        public byte[] ToBytes()
        {
            var b = new byte[Training ? TrainingByteLength : ByteLength];
            b[0] = Training ? TrainingFormatVersion : FormatVersion;
            if(Training) b[ByteLength] = 1;
            Put(b, 1, Seed); 
            Put(b, 5, P1Character);
            Put(b, 9, P2Character);
            Put(b, 13, StartHealth);
            Put(b, 17, StartMeter);
            return b;
        }

        public static MatchSettings FromBytes(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            bool v2 = data.Length == ByteLength && data[0] == FormatVersion;
            bool v3 = data.Length == TrainingByteLength && data[0] == TrainingFormatVersion && data[ByteLength] == 1; 
            if(!v2 && !v3) throw new FormatException("Unsupported match settings data");
            var m = new MatchSettings(Get(data, 1), Get(data, 5), Get(data, 9), Get(data, 13), Get(data, 17)) {Training = v3};
            if(!Characters.IsValid(m.P1Character) || !Characters.IsValid(m.P2Character)) throw new FormatException("Match Settings contains invalid character data");
            if (m.StartHealth < 0) throw new FormatException("Match Settings contains invalid start health");
            return m;
        }

        public override bool Equals(object obj)
        {
            var o = obj as MatchSettings;
            return o != null && Seed == o.Seed && P1Character == o.P1Character && P2Character == o.P2Character && 
            StartHealth == o.StartHealth && StartMeter == o.StartMeter && Training == o.Training;
        }

        public override int GetHashCode() => Seed ^ (P1Character << 8) ^ (P2Character << 16) ^ (StartHealth * 31) ^ (StartMeter * 131) ^ (Training ? 0x40000000 : 0);


        private void Put(byte[] b, int o, int v)
        {
           b[o] = (byte)v; b[o+1] = (byte)(v >> 8); b[o+2] = (byte)(v >> 16); b[o+3] = (byte)(v >> 24);
        }
        private static int Get(byte[] b, int o) => b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24);
    }
}