// NetworkProfile.cs

using System;
using System.Globalization;

namespace DFIR.Netcode.Relay
{
    public sealed class NetworkProfile : IEquatable<NetworkProfile>
    {
        public const int MaxRttMs = 2000, MaxJitterMs = 1000, MaxLossPermille = 1000;

        public readonly int RttMs;
        public readonly int JitterMs;
        public readonly int LossPermille;

        public static readonly NetworkProfile None = new NetworkProfile(0, 0, 0);

        public static readonly (string Name, NetworkProfile Profile)[] Presets =
        {
            ("NONE", None),
            ("GOOD", new NetworkProfile(40, 4, 0)),
            ("AVERAGE", new NetworkProfile(90, 10, 5)),
            ("POOR", new NetworkProfile(160, 25, 20)),
            ("BAD", new NetworkProfile(250, 45, 50))
        };

        public NetworkProfile(int rttMs, int jitterMs, int lossPermille)
        {
            RttMs = Clamp(rttMs, 0, MaxRttMs);
            JitterMs = Clamp(jitterMs, 0, MaxJitterMs);
            LossPermille = Clamp(lossPermille, 0, MaxLossPermille);
        }

        public bool IsNone => RttMs == 0 && JitterMs == 0 && LossPermille == 0;

        public static bool TryParse(string spec, out NetworkProfile profile)
        {
            profile = None;
            if (spec == null) return false;
            spec = spec.Trim();
            if (spec.Length == 0 || spec.Equals("none", StringComparison.OrdinalIgnoreCase)) return true;
            int rtt = 0, jitter = 0, loss = 0;
            foreach (string part in spec.Split(','))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) return false;
                string key = part.Substring(0, eq).Trim().ToLowerInvariant();
                string value = part.Substring(eq + 1).Trim();
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double doubleValue) || !double.IsFinite(doubleValue) || doubleValue < 0) return false;
                switch (key)
                {
                    case "rtt": case "ping": rtt = ToClampedInt(doubleValue, MaxRttMs); break;
                    case "jitter": jitter = ToClampedInt(doubleValue, MaxJitterMs); break;
                    case "loss": loss = LossPercentToPermille(doubleValue); break;
                    default: return false;
                }
            }
            profile = new NetworkProfile(rtt, jitter, loss);
            return true;
        }

        public string ToSpec()
        {
            if (IsNone) return "none";
            return string.Format(CultureInfo.InvariantCulture, "rtt={0},jitter={1},loss={2}", RttMs, JitterMs, LossPercentText);
        }

        string LossPercentText => (LossPermille / 10.0).ToString("0.#", CultureInfo.InvariantCulture);

        public string Describe()
        {
            if (IsNone) return "No simulated lag";
            return string.Format(CultureInfo.InvariantCulture, "+{0} MS PING, {1} MS JITTER, {2}% LOSS", RttMs, JitterMs, LossPercentText);
        }

        public bool Equals(NetworkProfile o) => o != null && o.RttMs == RttMs && o.JitterMs == JitterMs && o.LossPermille == LossPermille;
        public override bool Equals(object obj) => Equals(obj as NetworkProfile);
        public override int GetHashCode() => RttMs * 7919 ^ JitterMs * 31 ^ LossPermille;
        public override string ToString() => ToSpec();

        static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
        static int ToClampedInt(double value, int max) => (int)Math.Round(Math.Min(value, max));
        public static int LossPercentToPermille(double percent) => ToClampedInt(percent * 10, MaxLossPermille);
    }
}