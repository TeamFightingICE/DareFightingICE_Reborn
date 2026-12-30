// NetplayHandshake.cs


using System;
using DFIR.Core.Sim;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;


namespace DFIR.Netcode
{
    public sealed class NetplayHandshake : INetplayConnector
    {
        static readonly IPEndPoint AnySender = new IPEndPoint(IPAddress.Any, 0);
        const string Prefix = "DFIR1|";
        const int HelloIntervalMs = 250;
        const int StartRepeats = 5;
        public const int DefaultJoinTimeoutMs = 15000;
        public const int WelcomeTimeoutMs = 5000;

        readonly bool isHost;
        readonly string version;
        readonly Func<long> clockMs;
        readonly byte[] buffer = new byte[65536];
        Socket socket;
        EndPoint peer;
        long nextHelloMs, deadlineMs;
        bool welcomed;
        Task<string> resolving;
        string hostName = "";
        int hostPort;
        int hostCharacter, joinCharacter, seed, frameDelay;
        public ConnectState State { get; private set; } = ConnectState.Waiting;
        public string Error { get; private set; } = "";
        public int LocalPlayer => isHost ? 0 : 1;
        public int LocalPort { get; private set; }
        public string RemoteHost => peer is IPEndPoint ip ? ip.Address.ToString() : "";
        public int RemotePort => peer is IPEndPoint ip ? ip.Port : 0;
        public int P1Character => hostCharacter;
        public int P2Character => joinCharacter;
        public int Seed => seed;
        public int FrameDelay => frameDelay;
        public string Description => "DIRECT " + (isHost ? "HOST" : "TO " + RemoteHost + ":" + RemotePort);

        NetplayHandshake(bool isHost, string version, Func<long> clockMs)
        {
            this.isHost = isHost;
            this.version = version;
            this.clockMs = clockMs ?? StopwatchClock();
        }

        public static NetplayHandshake Host(int port, string gameVersion, int character, int seed, int frameDelay, Func<long> clockMs = null)
        {
            var h = new NetplayHandshake(true, gameVersion, clockMs)
            {
                hostCharacter = character,
                seed = seed,
                frameDelay = frameDelay,
            };
            if (!Relay.RelayProtocol.IsSafeField(h.version)) { h.Fail("INVALID GAME VERSION"); return h; }
            if (port <= 0 || port > 65535) { h.Fail("BAD PORT" + port); return h; }
            h.Open(port);
            return h;
        }

        public static NetplayHandshake Join(string host, int port, string gameVersion, int character, int timeoutMs = DefaultJoinTimeoutMs, Func<long> clockMs = null)
        {
            var h = new NetplayHandshake(false, gameVersion, clockMs) { joinCharacter = character, hostName = host ?? "", hostPort = port };
            if (!Relay.RelayProtocol.IsSafeField(h.version)) { h.Fail("INVALID GAME VERSION"); return h; }
            if (port <= 0 || port > 65535) { h.Fail("BAD PORT" + port); return h; }
            h.deadlineMs = h.clockMs() + timeoutMs;
            h.resolving = NetUtil.ResolveIPv4Async(host);
            if (h.resolving.IsCompleted) h.FinishResolving();
            return h;
        }

        bool FinishResolving()
        {
            if (!resolving.IsCompleted) return false;
            var t = resolving;
            resolving = null;
            if (t.Status != TaskStatus.RanToCompletion) { Fail("Failed to resolve host"); return false; }
            peer = new IPEndPoint(IPAddress.Parse(t.Result), hostPort);
            Open(0);
            return State == ConnectState.Waiting;
        }

        void Open(int port)
        {
            try
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true, Blocking = false };
                IgnoreConnectionReset(socket);
                socket.Bind(new IPEndPoint(IPAddress.Any, port));
                LocalPort = ((IPEndPoint)socket.LocalEndPoint).Port;
            }
            catch (Exception ex)
            {
                Fail("NOT AVAILABLE: " + ex.Message);
            }
        }

        static void IgnoreConnectionReset(Socket socket)
        {
            const int SIO_UDP_CONNRESET = -1744830452;
            try { socket.IOControl(SIO_UDP_CONNRESET, new byte[] { 0 }, null); }
            catch (Exception) { }
        }

        public void Poll()
        {
            if (State != ConnectState.Waiting) return;
            long now = clockMs();
            if (!isHost && now >= deadlineMs)
            {
                Fail(resolving != null ? "Address not found: " + hostName.ToUpperInvariant() : "NO ANSWER FROM THE HOST");
                return;
            }
            if (resolving != null && !FinishResolving()) return;
            if (socket == null) return;

            if (!isHost)
            {
                if (now >= nextHelloMs)
                {
                    Send(peer, "HELLO|" + version + "|" + joinCharacter.ToString(CultureInfo.InvariantCulture));
                    nextHelloMs = now + HelloIntervalMs;
                }
            }
            else if (welcomed && now >= deadlineMs)
            {
                peer = null;
                welcomed = false;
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
                catch (SocketException e) when (e.SocketErrorCode == SocketError.WouldBlock)
                {
                    break;
                }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset || e.SocketErrorCode == SocketError.MessageSize)
                {
                    continue;
                }
                catch (SocketException e)
                {
                    Fail("Socket error: " + e.Message);
                    return;
                }
                Handle(from, n);
            }
        }

        void Handle(EndPoint from, int length)
        {
            string text = length > Prefix.Length ? Encoding.ASCII.GetString(buffer, 0, length) : "";
            bool ours = text.StartsWith(Prefix, StringComparison.Ordinal);
            string[] parts = ours ? text.Substring(Prefix.Length).Split('|') : new string[0];

            if (isHost)
            {
                if (peer != null && !from.Equals(peer))
                {
                    if (ours && parts[0] == "HELLO") Send(from, "REJECT|THE HOST IS ALREADY IN A MATCH");
                    return;
                }
                if (!ours)
                {
                    if (welcomed) State = ConnectState.Ready;
                    return;
                }
                switch (parts[0])
                {
                    case "HELLO":
                        if (parts.Length < 3) return;
                        if (parts[1] != version) { Send(from, "REJECT|VERSION MISMATCH: HOST " + version + ", YOU " + parts[1]); return; }
                        if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int c)) return;
                        if (!Characters.IsValid(c)) { Send(from, "REJECT|INVALID CHARACTER: " + c); return; }
                        peer = from;
                        joinCharacter = c;
                        welcomed = true;
                        deadlineMs = clockMs() + WelcomeTimeoutMs;
                        Send(peer, "WELCOME|" + string.Join("|", hostCharacter.ToString(CultureInfo.InvariantCulture),
                            joinCharacter.ToString(CultureInfo.InvariantCulture), seed.ToString(CultureInfo.InvariantCulture),
                            frameDelay.ToString(CultureInfo.InvariantCulture)));
                        break;
                    case "START":
                        if (welcomed) State = ConnectState.Ready;
                        break;
                }
                return;
            }

            if (!ours || !from.Equals(peer)) return;
            switch (parts[0])
            {
                case "WELCOME":
                    if (parts.Length < 5 ||
                        !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hc) ||
                        !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int jc) ||
                        !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int s) ||
                        !int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int fd))
                        return;
                    if (!Characters.IsValid(hc) || !Characters.IsValid(jc) || jc != joinCharacter ||
                        fd < 0 || fd > GgpoNative.GGPO_MAX_PREDICTION_FRAMES)
                    {
                        Fail("THE HOST SENT INVALID MATCH SETTINGS");
                        return;
                    }
                    hostCharacter = hc; seed = s; frameDelay = fd;
                    for (int i = 0; i < StartRepeats; i++) Send(peer, "START");
                    State = ConnectState.Ready;
                    break;
                case "REJECT":
                    Fail(parts.Length > 1 ? parts[1] : "Rejected");
                    break;
            }
        }

        void Send(EndPoint to, string message)
        {
            try
            {
                byte[] data = Encoding.ASCII.GetBytes(Prefix + message);
                socket.SendTo(data, to);
            }
            catch (SocketException) { }
        }

        void Fail(string error)
        {
            State = ConnectState.Failed;
            Error = error;
            Dispose();
        }

        public void Dispose()
        {
            resolving = null;
            socket?.Close();
            socket = null;
        }

        static Func<long> StopwatchClock()
        {
            var sw = Stopwatch.StartNew();
            return () => sw.ElapsedMilliseconds;
        }

    }
}