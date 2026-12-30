// RelayServer.cs

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Text;

namespace DFIR.Netcode.Relay
{
    public sealed class RelayServer : IDisposable
    {
        static readonly IPEndPoint AnySender = new IPEndPoint(IPAddress.Any, 0);
        public const int WaitingRoomTimeoutMs = 10000;
        public const int MatchIdleTimeoutMs = 20000;
        public const int MaxRooms = 256, MaxRoomsPerAddress = 4, MaxFinishedRooms = 1000;
        public const int MaxRelayedPacketBytes = 4096;
        public const long MaxPendingBytes = 64L * 1024 * 1024;
        const int PendingOverhead = 64;
        public const long MaxPacketLogLines = 2000000;
        public const int MaxVersionLength = 32;

        public enum RoomState { Waiting, Matched, Finished }

        public sealed class Room
        {
            public string Code;
            public string Version;
            public RelayRoute Route;
            public NetworkProfile Profile;
            public int Seed;
            public int FrameDelay;
            public int HostCharacter, JoinCharacter;
            public IPEndPoint Host, Joiner;
            public RoomState State;
            public long CreatedMs, MatchedMs, LastHostMs, LastJoinMs, LastTrafficMs;
            public DateTime CreatedUtc;
            public readonly long[] Packets = new long[2], Dropped = new long[2], Bytes = new long[2], DelaySumMs = new long[2];
            internal RelayRandom Rng;
            internal StreamWriter PacketLog;

            public double MeanDelayMs(int dir) => Packets[dir] - Dropped[dir] > 0 ? (double)DelaySumMs[dir] / (Packets[dir] - Dropped[dir]) : 0;
        }

        struct Pending
        {
            public long DueMs;
            public long Seq;
            public IPEndPoint To;
            public byte[] Data;
        }

        readonly Socket socket;
        readonly Func<long> clockMs;
        readonly Action<string> log;
        readonly RelayRandom rng;
        readonly string logDirectory;
        readonly byte[] buffer = new byte[65536];
        readonly Dictionary<string, Room> roomsByCode = new Dictionary<string, Room>();
        readonly Dictionary<string, Room> roomsByEndpoint = new Dictionary<string, Room>();
        readonly List<Pending> pending = new List<Pending>();
        long pendingBytes;
        readonly List<Room> scratch = new List<Room>();
        long seq;

        public int Port { get; }
        public NetworkProfile DefaultProfile { get; }
        public bool ForceProfile { get; }
        public int ServerSeed { get; }
        public readonly List<Room> FinishedRooms = new List<Room>();

        public RelayServer(int port, NetworkProfile defaultProfile = null, bool forceProfile = false, int seed = 0,
                            string logDirectory = null, Func<long> clockMs = null, Action<string> log = null)
        {
            DefaultProfile = defaultProfile ?? NetworkProfile.None;
            ForceProfile = forceProfile;
            ServerSeed = seed != 0 ? seed : Environment.TickCount;
            rng = new RelayRandom(ServerSeed);
            this.logDirectory = logDirectory;
            this.log = log ?? (_ => { });
            if (clockMs == null)
            {
                var sw = Stopwatch.StartNew();
                clockMs = () => sw.ElapsedMilliseconds;
            }
            this.clockMs = clockMs;

            socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true, Blocking = false };
            try { socket.IOControl(-1744830452, new byte[] { 0 }, null); } catch (Exception) { }
            try
            {
                socket.Bind(new IPEndPoint(IPAddress.Any, port));
                Port = ((IPEndPoint)socket.LocalEndPoint).Port;
                if (logDirectory != null) Directory.CreateDirectory(logDirectory);
            }
            catch
            {
                socket.Close();
                throw;
            }
        }

        public IEnumerable<Room> Roms => roomsByCode.Values;

        public Room FindRoom(string code) => roomsByCode.TryGetValue(RelayProtocol.NormalizeCode(code), out var room) ? room : null;

        public void WaitForTraffic(int maxMs)
        {
            int wait = Math.Min(maxMs, int.MaxValue / 1000);
            if (pending.Count > 0) wait = (int)Math.Max(0, Math.Min(wait, pending[0].DueMs - clockMs()));
            if (wait <= 0) return;
            try { socket.Poll(wait * 1000, SelectMode.SelectRead); } catch (Exception) { }
        }

        public void Poll()
        {
            long now = clockMs();
            for (int guard = 0; guard < 4096; guard++)
            {
                EndPoint from = AnySender;
                int n;
                try
                {
                    if (socket.Available <= 0) break;
                    n = socket.ReceiveFrom(buffer, ref from);
                }
                catch (Exception) { break; }
                Handle((IPEndPoint)from, n, now);
            }
            SendDue(clockMs());
            Expire(now);
        }

        // control 
        void Handle(IPEndPoint from, int length, long now)
        {
            string[] f = RelayProtocol.Decode(buffer, length);
            roomsByEndpoint.TryGetValue(from.ToString(), out Room room);
            if (f == null)
            {
                if (room != null && room.State == RoomState.Matched) Forward(room, from, length, now);
                return;
            }
            if (room != null) Touch(room, from, now);

            switch (f[0])
            {
                case "CREATE": OnCreate(from, f, room, now); break;
                case "JOIN": OnJoin(from, f, room, now); break;
                case "READY": break;
                case "LEAVE":
                    if (room != null && room.State == RoomState.Waiting && from.Equals(room.Host))
                    {
                        log("ROOM " + room.Code + " HOST LEFT");
                        Remove(room);
                    }
                    break;
            }
        }

        void OnCreate(IPEndPoint from, string[] f, Room room, long now)
        {
            if (room != null)
            {
                if (room.State == RoomState.Waiting && from.Equals(room.Host)) Send(from, "ROOM|" + room.Code + "|" + DefaultProfile.ToSpec());
                else if (room.State == RoomState.Matched) SendMatch(room, from.Equals(room.Host) ? 0 : 1);
                return;
            }
            if (f.Length < 6 || !IsValidVersion(f[1]) ||
                !int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int character) ||
                !int.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay) ||
                !RelayProtocol.TryParseRoute(f[4], out RelayRoute route))
            {
                Send(from, "REJECT|BAD REQUEST");
                return;
            }
            NetworkProfile profile = DefaultProfile;
            if (!ForceProfile && !string.Equals(f[5], "default", StringComparison.OrdinalIgnoreCase))
            {
                if (!NetworkProfile.TryParse(f[5], out profile)) { Send(from, "REJECT|BAD NETWORK PROFILE"); return; }
            }
            if (route == RelayRoute.Direct) profile = NetworkProfile.None;

            string code = roomsByCode.Count < MaxRooms & RoomsFrom(from.Address) < MaxRoomsPerAddress ? NewCode() : null;
            if (code == null) { Send(from, "REJECT|ROOM LIMIT REACHED"); return; }
            room = new Room
            {
                Code = code,
                Version = f[1],
                Route = route,
                Profile = profile,
                FrameDelay = delay,
                HostCharacter = character,
                Host = from,
                State = RoomState.Waiting,
                CreatedMs = now,
                LastHostMs = now,
                CreatedUtc = DateTime.UtcNow,
            };
            roomsByCode[room.Code] = room;
            roomsByEndpoint[from.ToString()] = room;
            log(string.Format("ROOM {0} created by {1} ({2}, {3}, version {4})", room.Code, from, RelayProtocol.RouteName(route), profile.Describe(), room.Version));
            Send(from, "ROOM|" + room.Code + "|" + DefaultProfile.ToSpec());
        }

        void OnJoin(IPEndPoint from, string[] f, Room room, long now)
        {
            if (room != null)
            {
                if (room.State == RoomState.Matched) SendMatch(room, from.Equals(room.Host) ? 0 : 1);
                return;
            }
            if (f.Length < 4 || !IsValidVersion(f[2]) || f[1].Length > 16 || !int.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int character))
            {
                Send(from, "REJECT|BAD REQUEST");
                return;
            }
            string code = RelayProtocol.NormalizeCode(f[1]);
            if (!roomsByCode.TryGetValue(code, out room)) { Send(from, "REJECT|ROOM NOT FOUND"); return; }
            if (room.State != RoomState.Waiting) { Send(from, "REJECT|ROOM " + code + " IS FULL"); return; }
            if (room.Version != f[2]) { Send(from, "REJECT|VERSION MISMATCH: ROOM " + room.Version + " YOU " + f[2]); return; }

            room.Joiner = from;
            room.JoinCharacter = character;
            room.State = RoomState.Matched;
            room.MatchedMs = now;
            room.LastJoinMs = now;
            room.LastTrafficMs = now;
            room.Seed = rng.Next(int.MaxValue - 1) + 1;
            room.Rng = new RelayRandom(room.Seed);
            roomsByEndpoint[from.ToString()] = room;
            OpenPacketLog(room);
            log(string.Format("ROOM {0} matched: {1} (P1) vs {2} (P2), seed {3} ", room.Code, room.Host, room.Joiner, room.Seed));
            SendMatch(room, 0);
            SendMatch(room, 1);
        }

        void SendMatch(Room room, int player)
        {
            IPEndPoint me = player == 0 ? room.Host : room.Joiner;
            IPEndPoint other = player == 0 ? room.Joiner : room.Host;
            string target = room.Route == RelayRoute.Direct ? other.Address + "|" + other.Port : "-|0";
            Send(me, string.Join("|", "MATCH", room.Code, player.ToString(CultureInfo.InvariantCulture),
                                 room.HostCharacter.ToString(CultureInfo.InvariantCulture), room.JoinCharacter.ToString(CultureInfo.InvariantCulture),
                                 room.Seed.ToString(CultureInfo.InvariantCulture), room.FrameDelay.ToString(CultureInfo.InvariantCulture),
                                 RelayProtocol.RouteName(room.Route), target, room.Profile.ToSpec()));
        }

        static void Touch(Room room, IPEndPoint from, long now)
        {
            if (from.Equals(room.Host)) room.LastHostMs = now;
            else room.LastJoinMs = now;
            if (room.State == RoomState.Matched) room.LastTrafficMs = now;
        }

        string NewCode()
        {
            for (int attempt = 0; attempt < 1000; attempt++)
            {
                var sb = new StringBuilder(RelayProtocol.CodeLength);
                for (int i = 0; i < RelayProtocol.CodeLength; i++) sb.Append(RelayProtocol.CodeAlphabet[rng.Next(RelayProtocol.CodeAlphabet.Length)]);
                string code = sb.ToString();
                if (!roomsByCode.ContainsKey(code)) return code;
            }
            return null;
        }

        int RoomsFrom(IPAddress address)
        {
            int n = 0;
            foreach (var room in roomsByCode.Values)
                if (address.Equals(room.Host.Address)) n++;
            return n;
        }

        public static bool IsValidVersion(string version)
        {
            if (string.IsNullOrEmpty(version) || version.Length > MaxVersionLength || !char.IsLetterOrDigit(version[0])) return false;
            foreach (char c in version)
                if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '.' || c == '-' || c == '_')) return false;
            return true;
        }

        void Send(IPEndPoint to, string message)
        {
            try { socket.SendTo(RelayProtocol.Encode(message), to); }
            catch (SocketException) { }
        }

        //relay + network simualtion 

        void Forward(Room room, IPEndPoint from, int length, long now)
        {
            Touch(room, from, now);
            if (room.Route != RelayRoute.Relay) return;
            int dir = from.Equals(room.Host) ? 0 : 1;
            IPEndPoint to = dir == 0 ? room.Joiner : room.Host;
            room.Packets[dir]++;
            room.Bytes[dir] += length;

            var p = room.Profile;
            int delay = p.RttMs / 2 + (p.JitterMs > 0 ? room.Rng.Next(p.JitterMs + 1) : 0);
            bool simulatedLoss = p.LossPermille > 0 && room.Rng.Next(1000) < p.LossPermille;
            string action = simulatedLoss ? "drop"
                                          : length > MaxRelayedPacketBytes ? "oversize"
                                          : delay > 0 && pendingBytes + length + PendingOverhead > MaxPendingBytes ? "overflow"
                                          : "fwd";
            bool drop = action != "fwd";
            if (drop) room.Dropped[dir]++;
            else room.DelaySumMs[dir] += delay;
            if (room.PacketLog != null)
            {
                if (room.Packets[0] + room.Packets[1] > MaxPacketLogLines)
                    ClosePacketLog(room, "# packet log truncated at " + MaxPacketLogLines.ToString(CultureInfo.InvariantCulture) + " lines");
                else
                {
                    try
                    {
                        room.PacketLog.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4}", now - room.MatchedMs,
                                                           dir == 0 ? "P1>P2" : "P2>P1", length, action, drop ? 0 : delay));

                    }
                    catch (Exception e) when (IsFileError(e))
                    {
                        log("Packet log of room " + room.Code + " stopped " + e.Message);
                        ClosePacketLog(room, null);
                    }
                }

            }
            if (drop) return;

            if (delay == 0)
            {
                try { socket.SendTo(buffer, 0, length, SocketFlags.None, to); } catch (SocketException) { }
                return;
            }

            var data = new byte[length];
            Buffer.BlockCopy(buffer, 0, data, 0, length);
            pendingBytes += length + PendingOverhead;
            HeapPush(new Pending { DueMs = now + delay, Seq = seq++, To = to, Data = data });
        }

        void SendDue(long now)
        {
            while (pending.Count > 0 && pending[0].DueMs <= now)
            {
                Pending p = HeapPop();
                pendingBytes -= p.Data.Length + PendingOverhead;
                try { socket.SendTo(p.Data, p.To); } catch (SocketException) { }
            }
        }

        static bool Before(in Pending a, in Pending b) => a.DueMs < b.DueMs || (a.DueMs == b.DueMs && a.Seq < b.Seq);

        void HeapPush(Pending item)
        {
            int i = pending.Count;
            pending.Add(item);
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (!Before(pending[i], pending[parent])) break;
                (pending[i], pending[parent]) = (pending[parent], pending[i]);
                i = parent;
            }
        }

        Pending HeapPop()
        {
            Pending top = pending[0];
            int last = pending.Count - 1;
            pending[0] = pending[last];
            pending.RemoveAt(last);
            for (int i = 0; ;)
            {
                int l = 2 * i + 1, r = l + 1, m = i;
                if (l < last && Before(pending[l], pending[m])) m = l;
                if (r < last && Before(pending[r], pending[m])) m = r;
                if (m == i) break;
                (pending[i], pending[m]) = (pending[m], pending[i]);
                i = m;
            }
            return top;
        }

        void Expire(long now)
        {
            scratch.Clear();
            foreach (var room in roomsByCode.Values)
            {
                if (room.State == RoomState.Waiting && now - room.LastHostMs > WaitingRoomTimeoutMs) scratch.Add(room);
                else if (room.State == RoomState.Matched && now - room.LastTrafficMs > MatchIdleTimeoutMs) scratch.Add(room);
            }
            foreach (var room in scratch)
            {
                if (room.State == RoomState.Waiting) { log("ROOM " + room.Code + " expired (host gone)"); Remove(room); }
                else Finish(room, now);
            }
        }

        void Finish(Room room, long now)
        {
            room.State = RoomState.Finished;
            Remove(room);
            FinishedRooms.Add(room);
            if (FinishedRooms.Count > MaxFinishedRooms) FinishedRooms.RemoveAt(0);
            ClosePacketLog(room, null);
            log(string.Format(CultureInfo.InvariantCulture,
                "ROOM {0} finished after {1:0.0} s: P1>P2 {2} packets ({3} dropped, {4:0.0} ms added), P2>P1 {5} packets ({6} dropped, {7:0.0} ms added)",
                room.Code, (now - room.MatchedMs) / 1000.0, room.Packets[0], room.Dropped[0], room.MeanDelayMs(0),
                room.Packets[1], room.Dropped[1], room.MeanDelayMs(1)));
            WriteSummary(room, now);
        }

        void Remove(Room room)
        {
            roomsByCode.Remove(room.Code);
            if (room.Host != null) roomsByEndpoint.Remove(room.Host.ToString());
            if (room.Joiner != null) roomsByEndpoint.Remove(room.Joiner.ToString());
        }

        string RoomFilePrefix(Room room) => room.CreatedUtc.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + "_" + room.Code;

        void OpenPacketLog(Room room)
        {
            if (logDirectory == null || room.Route != RelayRoute.Relay) return;
            try
            {
                room.PacketLog = new StreamWriter(Path.Combine(logDirectory, "room_" + RoomFilePrefix(room) + ".csv"));
                room.PacketLog.WriteLine("t_ms,direction,bytes,action,added_delay_ms");
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                {
                    log("Could not open packet log:" + ex.Message);
                    ClosePacketLog(room, null);
                }
            }
        }

        static bool IsFileError(Exception ex) => ex is IOException || ex is UnauthorizedAccessException;

        void ClosePacketLog(Room room, string last)
        {
            var w = room.PacketLog;
            room.PacketLog = null;
            if (w == null) return;
            try
            {
                if (last != null) w.WriteLine(last);
                w.Dispose();
            }
            catch (Exception ex) when (IsFileError(ex)) { log("Packet log out of room " + room.Code + " could not be closed: " + ex.Message); }
        }

        void WriteSummary(Room room, long now)
        {
            if (logDirectory == null) return;
            string path = Path.Combine(logDirectory, "rooms.csv");
            try
            {
                bool header = !File.Exists(path);
                using (var w = new StreamWriter(path, true))
                {
                    if (header)
                        w.WriteLine("created_utc,code,version,route,rtt_ms,jitter_ms,loss_percent,seed,frame_delay,p1_address,p2_address,p1_character,p2_character," +
                                    "duration_s,p1_to_p2_packets,p1_to_p2_dropped,p1_to_p2_mean_added_ms,p2_to_p1_packets,p2_to_p1_dropped,p2_to_p1_mean_added_ms");
                    w.WriteLine(string.Format(CultureInfo.InvariantCulture,
                        "{0:o},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12},{13:0.0},{14},{15},{16:0.0},{17},{18},{19:0.0}",
                        room.CreatedUtc, room.Code, room.Version, RelayProtocol.RouteName(room.Route), room.Profile.RttMs, room.Profile.JitterMs,
                        room.Profile.LossPermille / 10.0, room.Seed, room.FrameDelay, room.Host, room.Joiner, room.HostCharacter, room.JoinCharacter,
                        (now - room.MatchedMs) / 1000.0, room.Packets[0], room.Dropped[0], room.MeanDelayMs(0), room.Packets[1], room.Dropped[1], room.MeanDelayMs(1)));
                }
            }
            catch (Exception ex) when (IsFileError(ex)) { log("Could not write rooms.csv: " + ex.Message); }
        }

        public void Dispose()
        {
            long now = clockMs();
            scratch.Clear();
            scratch.AddRange(roomsByCode.Values);
            foreach (var room in scratch)
            {
                if (room.State == RoomState.Matched) Finish(room, now);
                else Remove(room);
            }
            socket.Close();
        }
    }
}