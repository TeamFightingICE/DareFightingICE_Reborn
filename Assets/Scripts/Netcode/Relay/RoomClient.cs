// RoomClient.cs

using System;
using DFIR.Core.Sim;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace DFIR.Netcode.Relay
{
    public sealed class RoomClient : INetplayConnector
    {
        static readonly IPEndPoint AnySender = new IPEndPoint(IPAddress.Any, 0);
        public const int ServerTimeoutMs = 8000;
        const int RequestIntervalMs = 250;
        const int ReadyRepeats = 5;

        readonly bool isHost;
        readonly string version;
        readonly int character;
        readonly Func<long> clockMs;
        readonly byte[] buffer = new byte[65536];
        string request;
        Socket socket;
        IPEndPoint server;
        long nextRequestMs, lastHeardMs;
        Task<string> resolving;
        string serverName = "";
        int serverPort;

        int p1Character, p2Character, seed, frameDelay, localPlayer;
        string remoteHost = "";
        int remotePort;

        public ConnectState State { get; private set; } = ConnectState.Waiting;
        public string Error { get; private set; } = "";
        public string RoomCode { get; private set; } = "";
        public NetworkProfile ServerDefaultProfile { get; private set; } = NetworkProfile.None;
        public RelayRoute Route { get; private set; }
        public NetworkProfile Profile { get; private set; } = NetworkProfile.None;
        public int LocalPlayer => localPlayer;
        public int LocalPort { get; private set; }
        public string RemoteHost => remoteHost;
        public int RemotePort => remotePort;
        public int P1Character => p1Character;
        public int P2Character => p2Character;
        public int Seed => seed;
        public int FrameDelay => frameDelay;
        public string Description => RelayProtocol.RouteName(Route) + " ROOM " + RoomCode + (Route == RelayRoute.Relay ? ", " + Profile.Describe() : "");

        RoomClient(bool isHost, string version, int character, Func<long> clockMs)
        {
            this.isHost = isHost;
            this.version = version;
            this.character = character;
            if (clockMs == null)
            {
                var sw = Stopwatch.StartNew();
                clockMs = () => sw.ElapsedMilliseconds;
            }
            this.clockMs = clockMs;
        }

        public static RoomClient CreateRoom(string serverHost, int serverPort, string gameVersion, int character, int frameDelay,
                                            RelayRoute route, string profileSpec = "default", Func<long> clockMs = null)
        {
            var c = new RoomClient(true, gameVersion, character, clockMs);
            if (string.IsNullOrEmpty(profileSpec)) profileSpec = "default";
            c.request = string.Join("|", "CREATE", c.version, character.ToString(CultureInfo.InvariantCulture),
                                    frameDelay.ToString(CultureInfo.InvariantCulture), RelayProtocol.RouteName(route), profileSpec);
            if (!RelayProtocol.IsSafeField(c.version) || !RelayProtocol.IsSafeField(profileSpec)) { c.Fail("INVALID GAME VERSION OR NETWORK PROFILE"); return c; }
            c.Open(serverHost, serverPort);
            return c;
        }

        public static RoomClient JoinRoom(string serverHost, int serverPort, string code, string gameVersion, int character, Func<long> clockMs = null)
        {
            var c = new RoomClient(false, gameVersion, character, clockMs);
            c.RoomCode = RelayProtocol.NormalizeCode(code);
            c.request = string.Join("|", "JOIN", c.RoomCode, c.version, character.ToString(CultureInfo.InvariantCulture));
            if (c.RoomCode.Length == 0) { c.Fail("TYPE THE ROOM CODE FIRST"); return c; }
            if (!RelayProtocol.IsValidCode(c.RoomCode)) { c.Fail("NOT A ROOM CODE: " + (RelayProtocol.IsSafeField(c.RoomCode) ? c.RoomCode : "?")); return c; }
            if (!RelayProtocol.IsSafeField(c.version)) { c.Fail("INVALID GAME VERSION"); return c; }
            c.Open(serverHost, serverPort);
            return c;
        }

        void Open(string host, int port)
        {
            if (port <= 0 || port > 65535) { Fail("BAD SERVER PORT " + port); return; }
            serverName = host ?? "";
            serverPort = port;
            lastHeardMs = clockMs();
            resolving = NetUtil.ResolveIPv4Async(host);
            if (resolving.IsCompleted) FinishResolving();
        }

        bool FinishResolving()
        {
            if (!resolving.IsCompleted) return false;
            var t = resolving;
            resolving = null;
            if (t.Status != TaskStatus.RanToCompletion) { Fail("SERVER ADDRESS NOT FOUND: " + serverName.ToUpperInvariant()); return false; }
            server = new IPEndPoint(IPAddress.Parse(t.Result), serverPort);
            try
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true, Blocking = false };
                try { socket.IOControl(-1744830452, new byte[] { 0 }, null); } catch (Exception) { }
                socket.Bind(new IPEndPoint(IPAddress.Any, 0));
                LocalPort = ((IPEndPoint)socket.LocalEndPoint).Port;
            }
            catch (SocketException e)
            {
                Fail("NETWORK ERROR (" + e.SocketErrorCode.ToString().ToUpperInvariant() + ")");
                return false;
            }
            lastHeardMs = clockMs();
            return true;
        }

        public void Poll()
        {
            if (State != ConnectState.Waiting) return;
            long now = clockMs();
            if (now - lastHeardMs > ServerTimeoutMs)
            {
                Fail(resolving != null ? "SERVER ADDRESS NOT FOUND: " + serverName.ToUpperInvariant()
                    : RoomCode.Length > 0 && isHost ? "LOST THE CONNECTION TO THE SERVER" : "NO RESPONSE FROM SERVER");
                return;
            }
            if (resolving != null && !FinishResolving()) return;
            if (socket == null) return;
            if (now >= nextRequestMs)
            {
                Send(request);
                nextRequestMs = now + RequestIntervalMs;
            }
            for (int guard = 0; guard < 64 && State == ConnectState.Waiting; guard++)
            {
                EndPoint from = AnySender;
                int n;
                try
                {
                    if (socket.Available <= 0) break;
                    n = socket.ReceiveFrom(buffer, ref from);
                }
                catch (SocketException) { break; }
                if (!from.Equals(server)) continue;
                string[] f = RelayProtocol.Decode(buffer, n);
                if (f == null) continue;
                lastHeardMs = now;
                Handle(f);
            }
        }

        void Handle(string[] f)
        {
            switch (f[0])
            {
                case "ROOM":
                    if (!isHost || f.Length < 2 || !RelayProtocol.IsValidCode(f[1])) return;
                    RoomCode = f[1];
                    if (f.Length > 2 && NetworkProfile.TryParse(f[2], out var def)) ServerDefaultProfile = def;
                    break;
                case "REJECT":
                    Fail(f.Length > 1 ? f[1] : "THE SERVER REFUSED");
                    break;
                case "MATCH":
                    if (f.Length < 11 ||
                        !RelayProtocol.IsValidCode(f[1]) || (RoomCode.Length > 0 && f[1] != RoomCode) ||
                        !int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int player) ||
                        !int.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int p1) ||
                        !int.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int p2) ||
                        !int.TryParse(f[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out int matchSeed) ||
                        !int.TryParse(f[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay) ||
                        !RelayProtocol.TryParseRoute(f[7], out RelayRoute route) ||
                        !int.TryParse(f[9], NumberStyles.Integer, CultureInfo.InvariantCulture, out int targetPort) ||
                        !NetworkProfile.TryParse(f[10], out NetworkProfile profile))
                        return;
                    if (player != (isHost ? 0 : 1) || !Characters.IsValid(p1) || !Characters.IsValid(p2) ||
                        delay < 0 || delay > GgpoNative.GGPO_MAX_PREDICTION_FRAMES ||
                        (route == RelayRoute.Direct && (!RelayProtocol.TryParseIPv4(f[8], out _) || targetPort < 1 || targetPort > 65535)))
                    {
                        Fail("THE SERVER SENT INVALID MATCH SETTINGS");
                        return;
                    }
                    RoomCode = f[1];
                    localPlayer = player; p1Character = p1; p2Character = p2; seed = matchSeed; frameDelay = delay;
                    Route = route;
                    Profile = profile;
                    if (route == RelayRoute.Relay) { remoteHost = server.Address.ToString(); remotePort = server.Port; }
                    else { remoteHost = f[8]; remotePort = targetPort; }
                    for (int i = 0; i < ReadyRepeats; i++) Send("READY");
                    State = ConnectState.Ready;
                    break;
            }
        }

        void Send(string message)
        {
            try { socket.SendTo(RelayProtocol.Encode(message), server); }
            catch (SocketException) { }
        }

        void Fail(string error)
        {
            State = ConnectState.Failed;
            Error = error;
            Close();
        }

        void Close()
        {
            resolving = null;
            socket?.Close();
            socket = null;
        }

        public void Dispose()
        {
            if (socket != null && isHost && State == ConnectState.Waiting) Send("LEAVE");
            Close();
        }
    }
}