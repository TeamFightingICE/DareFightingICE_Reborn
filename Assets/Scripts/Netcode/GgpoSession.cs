// GgpoSession.cs

using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using DFIR.Core;

namespace DFIR.Netcode
{
    public sealed class GgpoSession : GgpoSessionBase
    {
        public const int ConfirmationLag = GgpoNative.GGPO_MAX_PREDICTION_FRAMES - 1;
        readonly int localPlayerIndex;
        int localHandle = GgpoNative.GGPO_INVALID_HANDLE;
        int remoteHandle = GgpoNative.GGPO_INVALID_HANDLE;
        GgpoSession relay;
        readonly bool isRelay;
        public const int WarmupDisconnectTimeoutMs = 3600 * 1000;
        public const int SynchronizeTimeoutMs = 30000;

        Func<long> clockMs;
        long startedMs;
        int disconnectTimeoutMs, disconnectNotifyStartMs, warmupNotifyMs;
        bool timeoutsArmed;

        long interruptedSinceMs = -1;

        GgpoSession(IRollbackGame game, int localPlayerIndex, bool isRelay) : base(game)
        {
            this.localPlayerIndex = localPlayerIndex;
            this.isRelay = isRelay;
        }

        public int LocalPlayerIndex => localPlayerIndex;

        public bool IsLocalVersus => localPlayerIndex < 0;

        public int LocalPort { get; private set; }
        public int RemotePort { get; private set; }
        public static GgpoSession CreateNetplay(IRollbackGame game, int localPlayerIndex, int localPort, string remoteHost, int remotePort,
        int frameDelay = 2, int disconnectTimeoutMs = 3000, int disconnectNotifyStartMs = 1000, Func<long> clockMs = null)
        {
            if (localPlayerIndex != 0 && localPlayerIndex != 1) throw new ArgumentOutOfRangeException(nameof(localPlayerIndex));
            if (frameDelay < 0 || frameDelay > GgpoNative.GGPO_MAX_PREDICTION_FRAMES) throw new ArgumentOutOfRangeException(nameof(frameDelay));
            if (disconnectTimeoutMs < 0) throw new ArgumentOutOfRangeException(nameof(disconnectTimeoutMs));
            if (disconnectNotifyStartMs < 0) throw new ArgumentOutOfRangeException(nameof(disconnectNotifyStartMs));
            CheckPort(localPort, nameof(localPort));
            CheckPort(remotePort, nameof(remotePort));
            string ip = NetUtil.ResolveIPv4(remoteHost);

            if (disconnectTimeoutMs > 0 && disconnectNotifyStartMs >= disconnectTimeoutMs)
                throw new ArgumentOutOfRangeException(nameof(disconnectNotifyStartMs), "must be below disconnectTimeoutMs");

            var s = new GgpoSession(game, localPlayerIndex, false);
            s.clockMs = clockMs ?? StopwatchClock();
            s.startedMs = s.clockMs();
            s.disconnectTimeoutMs = disconnectTimeoutMs;
            s.disconnectNotifyStartMs = disconnectNotifyStartMs;
            s.timeoutsArmed = disconnectTimeoutMs == 0;
            s.warmupNotifyMs = disconnectNotifyStartMs > 0 ? disconnectNotifyStartMs : Math.Max(1, disconnectTimeoutMs / 2);
            try
            {
                if (s.timeoutsArmed) s.Open(localPort, 0, disconnectNotifyStartMs);
                else s.Open(localPort, WarmupDisconnectTimeoutMs, s.warmupNotifyMs);
                s.AddPlayers(localPlayerIndex, ip, remotePort, frameDelay);
                return s;
            }
            catch
            {
                s.Dispose();
                throw;
            }
        }
        public static GgpoSession CreateLocal(IRollbackGame game, int mainPort = 0, int relayPort = 0)
        {
            if (mainPort == 0) mainPort = NetUtil.FindFreeUdpPort();
            if (relayPort == 0) relayPort = NetUtil.FindFreeUdpPort(mainPort);
            CheckPort(mainPort, nameof(mainPort));
            CheckPort(relayPort, nameof(relayPort));
            if (mainPort == relayPort) throw new ArgumentException("mainPort and relayPort must differ");

            var s = new GgpoSession(game, -1, false);
            try
            {
                s.Open(mainPort, 0, 0);
                s.relay = new GgpoSession(new RelayGame(), 1, true);
                s.relay.Open(relayPort, 0, 0);
                s.AddPlayers(0, "127.0.0.1", relayPort, 0);
                s.relay.AddPlayers(1, "127.0.0.1", mainPort, 0);
                return s;
            }
            catch
            {
                s.Dispose();
                throw;
            }
        }

        static Func<long> StopwatchClock()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            return () => sw.ElapsedMilliseconds;
        }

        static void CheckPort(int port, string name)
        {
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(name, "UDP port must be 1..65535");
        }
        void Open(int localPort, int timeoutMs, int notifyMs)
        {
            NetUtil.EnsureUdpPortFree(localPort);
            LocalPort = localPort;

            var cb = Callbacks;
            var prev = EnterNative();
            try
            {
                CheckStart(GgpoNative.ggpo_start_session(out handle, ref cb, GameName, NumPlayers, InputSize, (ushort)localPort), "ggpo_start_session");
                CheckStart(GgpoNative.ggpo_set_disconnect_timeout(handle, timeoutMs), "ggpo_set_disconnect_timeout");
                CheckStart(GgpoNative.ggpo_set_disconnect_notify_start(handle, notifyMs), "ggpo_set_disconnect_notify_start");
            }
            finally
            {
                ExitNative(prev);
            }
            AfterNative();
        }

        void AddPlayers(int localIndex, string remoteIp, int remotePort, int frameDelay)
        {
            RemotePort = remotePort;
            var prev = EnterNative();
            try
            {
                int remoteIndex = 1 - localIndex;
                var local = GGPOPlayer.Local(localIndex + 1);
                var remote = GGPOPlayer.Remote(remoteIndex + 1, remoteIp, (ushort)remotePort);
                if (localIndex == 0)
                {
                    CheckStart(GgpoNative.ggpo_add_player(handle, ref local, out localHandle), "ggpo_add_player(local)");
                    CheckStart(GgpoNative.ggpo_add_player(handle, ref remote, out remoteHandle), "ggpo_add_player(remote)");
                }
                else
                {
                    CheckStart(GgpoNative.ggpo_add_player(handle, ref remote, out remoteHandle), "ggpo_add_player(remote)");
                    CheckStart(GgpoNative.ggpo_add_player(handle, ref local, out localHandle), "ggpo_add_player(local)");
                }
                CheckStart(GgpoNative.ggpo_set_frame_delay(handle, localHandle, frameDelay), "ggpo_set_frame_delay");
            }
            finally
            {
                ExitNative(prev);
            }
            AfterNative();
        }

        public override void Poll()
        {
            if (!CanUseNative()) return;
            if (!timeoutsArmed && Status == SessionStatus.Disconnected) return;
            Idle();
            if (relay != null && relay.CanUseNative()) relay.Idle();
            CheckWarmupTimeout();
        }

        protected override void HandleEvent(GGPOEvent e)
        {
            base.HandleEvent(e);
            if (e.code == GGPOEventCode.GGPO_EVENTCODE_CONNECTION_INTERRUPTED) interruptedSinceMs = clockMs != null ? clockMs() : 0;
            else if (e.code == GGPOEventCode.GGPO_EVENTCODE_CONNECTION_RESUMED) interruptedSinceMs = -1;
        }
        void CheckWarmupTimeout()
        {
            if (timeoutsArmed || clockMs == null) return;
            // GGPO never times out a peer that never answers the sync handshake (e.g. failed hole punch).
            if (Status == SessionStatus.Synchronizing)
            {
                if (clockMs() - startedMs >= SynchronizeTimeoutMs) SetStatus(SessionStatus.Disconnected);
                return;
            }
            if (interruptedSinceMs < 0 || Status != SessionStatus.Interrupted) return;
            long silentMs = warmupNotifyMs + (clockMs() - interruptedSinceMs);
            if (silentMs >= disconnectTimeoutMs) SetStatus(SessionStatus.Disconnected);
        }
        void ArmTimeouts()
        {
            timeoutsArmed = true;
            var prev = EnterNative();
            try
            {
                GgpoNative.ggpo_set_disconnect_timeout(handle, disconnectTimeoutMs);
                GgpoNative.ggpo_set_disconnect_notify_start(handle, disconnectNotifyStartMs);
            }
            finally { ExitNative(prev); }
            AfterNative();
        }

        public override bool AdvanceFrame(ushort localP1Input, ushort localP2Input)
        {
            ThrowIfUnusable();
            if (handle == IntPtr.Zero) return false;
            var st = Status;
            if (st == SessionStatus.Synchronizing || st == SessionStatus.Disconnected || st == SessionStatus.Desynced) return false;

            if (relay == null && waitFrames > 0)
            {
                waitFrames--;
                return false;
            }

            int f = Game.Frame;
            ushort mine = Sanitize(localPlayerIndex == 1 ? localP2Input : localP1Input);
            if (AddLocalInput(localHandle, mine) != GGPOErrorCode.GGPO_OK)
            {
                CheckWarmupTimeout();
                return false;
            }
            if (!timeoutsArmed && f >= GgpoNative.GGPO_MAX_PREDICTION_FRAMES) ArmTimeouts();

            if (relay != null)
            {
                relay.Idle();
                relay.RelayCatchUp(Sanitize(localP2Input), f);
                Idle();
            }

            SyncStepAdvance();
            if (f >= GgpoNative.GGPO_MAX_PREDICTION_FRAMES) ConfirmThrough(f - ConfirmationLag);
            return true;
        }
        void RelayCatchUp(ushort p2Input, int throughFrame)
        {
            if (!CanUseNative() || Status == SessionStatus.Synchronizing || IsTerminal(Status)) return;
            while (Game.Frame <= throughFrame)
            {
                int f = Game.Frame;
                if (AddLocalInput(localHandle, p2Input) != GGPOErrorCode.GGPO_OK) return;
                SyncStepAdvance();
                if (f >= GgpoNative.GGPO_MAX_PREDICTION_FRAMES) ConfirmThrough(f - ConfirmationLag);
            }
        }

        public override SessionStats Stats
        {
            get
            {
                var s = base.Stats;
                if (relay != null) return s;
                if (CanUseNative() && remoteHandle != GgpoNative.GGPO_INVALID_HANDLE && Status != SessionStatus.Synchronizing)
                {
                    var prev = EnterNative();
                    try
                    {
                        if (GgpoNative.ggpo_get_network_stats(handle, remoteHandle, out var n) == GGPOErrorCode.GGPO_OK)
                        {
                            s.PingMs = n.ping;
                            s.KbpsSent = n.kbps_sent;
                            s.SendQueue = n.send_queue_len;
                            s.RecvQueue = n.recv_queue_len;
                            s.LocalFramesBehind = n.local_frames_behind;
                            s.RemoteFramesBehind = n.remote_frames_behind;
                        }
                    }
                    finally { ExitNative(prev); }
                    AfterNative();
                }
                return s;
            }
        }

        protected override void DisposeChildren()
        {
            if (relay != null) relay.Dispose();
        }
        sealed class RelayGame : IRollbackGame
        {
            int frame;

            public int Frame => frame;
            public bool IsFinished => false;
            public void Step(ushort p1Input, ushort p2Input) { frame++; }
            public byte[] SaveState() => BitConverter.GetBytes(frame);

            public void LoadState(byte[] state)
            {
                if (state == null || state.Length != 4) throw new FormatException("Bad relay state");
                frame = BitConverter.ToInt32(state, 0);
            }

            public uint Checksum() => StateHash.Fnv1a(SaveState());
        }
    }
    public static class NetUtil
    {
        public static int FindFreeUdpPort(int avoid = 0)
        {
            for (int attempt = 0; attempt < 16; attempt++)
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.ExclusiveAddressUse = true;
                    s.Bind(new IPEndPoint(IPAddress.Any, 0));
                    int port = ((IPEndPoint)s.LocalEndPoint).Port;
                    if (port != avoid) return port;
                }
            }
            throw new InvalidOperationException("No free UDP port found");
        }
        public static void EnsureUdpPortFree(int port)
        {
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.ExclusiveAddressUse = true;
                    s.Bind(new IPEndPoint(IPAddress.Any, port));
                }
            }
            catch (SocketException e)
            {
                throw new InvalidOperationException("UDP port " + port + " is not available: " + e.Message, e);
            }
        }

        public static string ResolveIPv4(string host) => ResolveIPv4Async(host).GetAwaiter().GetResult();

        public static Task<string> ResolveIPv4Async(string host)
        {
            var t = Resolve(host);
            t.ContinueWith(x => { _ = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            return t;
        }

        static async Task<string> Resolve(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Remote host is empty", nameof(host));
            host = host.Trim();
            IPAddress ip;
            if (!IPAddress.TryParse(host, out ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            {
                ip = null;
                foreach (var a in await Dns.GetHostAddressesAsync(host).ConfigureAwait(false))
                {
                    if (a.AddressFamily == AddressFamily.InterNetwork) { ip = a; break; }
                }
                if (ip == null) throw new ArgumentException("No IPv4 address for '" + host + "'", nameof(host));
            }
            byte first = ip.GetAddressBytes()[0];
            if (first == 0 || first >= 224)
                throw new ArgumentException("Invalid remote address " + ip, nameof(host));
            return ip.ToString();
        }
    }
}
