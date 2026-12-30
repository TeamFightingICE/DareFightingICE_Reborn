// RelayProtocol.cs

using System;
using System.Text;

namespace DFIR.Netcode.Relay
{
    public enum RelayRoute { Relay = 0, Direct = 1 }

    public static class RelayProtocol
    {
        public const string Prefix = "DFIRS1|";
        public const int DefaultServerPort = 7100;

        public const string CodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        public const int CodeLength = 4;
        public static byte[] Encode(string message) => Encoding.ASCII.GetBytes(Prefix + message);

        public static string[] Decode(byte[] data, int length)
        {
            if (length < Prefix.Length) return null;
            for (int i = 0; i < Prefix.Length; i++)
                if (data[i] != Prefix[i]) return null;
            return Encoding.ASCII.GetString(data, Prefix.Length, length - Prefix.Length).Split('|');
        }

        public static string RouteName(RelayRoute route) => route == RelayRoute.Direct ? "DIRECT" : "RELAY";

        public static bool TryParseRoute(string s, out RelayRoute route)
        {
            route = RelayRoute.Relay;
            if (string.Equals(s, "RELAY", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(s, "DIRECT", StringComparison.OrdinalIgnoreCase)) { route = RelayRoute.Direct; return true; }
            return false;
        }

        public static string NormalizeCode(string code) => (code ?? "").Trim().ToUpperInvariant();

        public static bool IsValidCode(string code)
        {
            if (code == null || code.Length != CodeLength) return false;
            foreach (char c in code) if (CodeAlphabet.IndexOf(c) < 0) return false;
            return true;
        }

        public static bool IsSafeField(string s)
        {
            if (s == null) return false;
            foreach (char c in s) if (c < 0x20 || c > 0x7E || c == '|') return false;
            return true;
        }

        public static bool TryParseIPv4(string s, out System.Net.IPAddress ip)
        {
            if (!System.Net.IPAddress.TryParse(s, out ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
                s.Split('.').Length != 4)
                return false;
            byte first = ip.GetAddressBytes()[0];
            return first != 0 && first < 224;
        }
    }

    public sealed class RelayRandom
    {
        uint state;

        public RelayRandom(int seed)
        {
            state = (uint)seed ^ 0xE3779B9u;
            if (state == 0) state = 1;
        }

        public uint NextUInt()
        {
            uint x = state;
            x ^= x << 13; x ^= x >> 17; x ^= x << 5;
            return state = x;
        }

        public int Next(int max) => (int)(NextUInt() % (uint)max);
    }
}