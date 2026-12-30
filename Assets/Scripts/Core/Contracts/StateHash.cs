// StateHash.cs
// Checksum utility for verifying game state across machines in a rollback netcode implementation
// Uses the FNV-1a hash algorithm for fast and simple hashing of byte arrays

namespace DFIR.Core
{
    public struct StateHash
    {
        public static uint Fnv1a(byte[] data) => Fnv1a(data, 0, data.Length);
        public static uint Fnv1a(byte[] data, int offset, int count)
        {
            uint hash = 2166136261u;
            int end = offset + count;
            for (int i = offset; i < end; i++)
            {
                hash ^= data[i];
                hash *= 16777619u;
            }
            return hash;
        }
    }
}