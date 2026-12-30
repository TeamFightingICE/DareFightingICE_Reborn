// GgpoNative.cs
// Native bindings for GGPO networking library

using System;
using System.Runtime.InteropServices;

namespace DFIR.Netcode
{
    public enum GGPOErrorCode
    {
        GGPO_OK = 0,
        GGPO_ERRORCODE_SUCCESS = 0,
        GGPO_ERRORCODE_GENERAL_FAILURE = -1,
        GGPO_ERRORCODE_INVALID_SESSION = 1,
        GGPO_ERRORCODE_INVALID_PLAYER_HANDLE = 2,
        GGPO_ERRORCODE_PLAYER_OUT_OF_RANGE = 3,
        GGPO_ERRORCODE_PREDICTION_THRESHOLD = 4,
        GGPO_ERRORCODE_UNSUPPORTED = 5,
        GGPO_ERRORCODE_NOT_SYNCHRONIZED = 6,
        GGPO_ERRORCODE_IN_ROLLBACK = 7,
        GGPO_ERRORCODE_INPUT_DROPPED = 8,
        GGPO_ERRORCODE_PLAYER_DISCONNECTED = 9,
        GGPO_ERRORCODE_TOO_MANY_SPECTATORS = 10,
        GGPO_ERRORCODE_INVALID_REQUEST = 11,
    }

    public enum GGPOPLayerType
    {
        GGPO_PLAYERTYPE_LOCAL = 0,
        GGPO_PLAYERTYPE_REMOTE = 1,
        GGPO_PLAYERTYPE_SPECTATOR = 2,
    }

    public enum GGPOEventCode
    {
        GGPO_EVENTCODE_CONNECTED_TO_PEER = 1000,
        GGPO_EVENTCODE_SYNCHRONIZING_WITH_PEER = 1001,
        GGPO_EVENTCODE_SYNCHRONIZED_WITH_PEER = 1002,
        GGPO_EVENTCODE_RUNNING = 1003,
        GGPO_EVENTCODE_DISCONNECTED_FROM_PEER = 1004,
        GGPO_EVENTCODE_TIMESYNC = 1005,
        GGPO_EVENTCODE_CONNECTION_INTERRUPTED = 1006,
        GGPO_EVENTCODE_CONNECTION_RESUMED = 1007,
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct GGPOPlayer
    {
        public int size;
        public GGPOPLayerType type;
        public int player_num;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string ip_address;
        public ushort port;
        public static readonly int NativeSize = Marshal.SizeOf(typeof(GGPOPlayer));

        public static GGPOPlayer Local(int playerNum)
        {
            return new GGPOPlayer { size = NativeSize, type = GGPOPLayerType.GGPO_PLAYERTYPE_LOCAL, player_num = playerNum, ip_address = "", port = 0 };
        }

        public static GGPOPlayer Remote(int playerNum, string ipAddress, ushort port)
        {
            return new GGPOPlayer { size = NativeSize, type = GGPOPLayerType.GGPO_PLAYERTYPE_REMOTE, player_num = playerNum, ip_address = ipAddress, port = port };
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    public struct GGPOEvent
    {
        [FieldOffset(0)] public GGPOEventCode code;
        [FieldOffset(4)] public int player;
        [FieldOffset(4)] public int frames_ahead;
        [FieldOffset(8)] public int count;
        [FieldOffset(8)] public int disconnect_timeout;
        [FieldOffset(12)] public int total;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GGPONetworkStats
    {
        public int send_queue_len;
        public int recv_queue_len;
        public int ping;
        public int kbps_sent;
        public int local_frames_behind;
        public int remote_frames_behind;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GGPOSessionCallbacks
    {
        public IntPtr begin_game;
        public IntPtr save_game_state;
        public IntPtr load_game_state;
        public IntPtr log_game_state;
        public IntPtr free_buffer;
        public IntPtr advance_frame;
        public IntPtr on_event;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool GGPOBeginGameCallback(IntPtr game);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool GGPOSaveGameStateCallback(IntPtr game, IntPtr len, IntPtr checksum, int frame);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool GGPOLoadGameStateCallback(IntPtr buffer, int len);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool GGPOLogGameStateCallback(IntPtr filename, IntPtr buffer, int len);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void GGPOFreeBufferCallback(IntPtr buffer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool GGPOAdvanceFrameCallback(int flags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool GGPOOnEventCallback(IntPtr info);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool GGPOPredictInputCallback(int queue, int frame, int lastRecievedFrame, IntPtr prediction, int size);

    public static class GgpoNative
    {
        public const string Dll = "GGPO";
        public const int GGPO_MAX_PLAYERS = 4;
        public const int GGPO_MAX_PREDICTION_FRAMES = 8;
        public const int GGPO_MAX_SPECTATORS = 32;
        public const int GGPO_SPECTATOR_INPUT_INTERVAL = 4;
        public const int GGPO_INVALID_HANDLE = -1;

        public static bool Succeeded(GGPOErrorCode result) => result == GGPOErrorCode.GGPO_ERRORCODE_SUCCESS;

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern GGPOErrorCode ggpo_start_session(out IntPtr session, ref GGPOSessionCallbacks callbacks,
            [MarshalAs(UnmanagedType.LPStr)] string game, int num_players, int input_size, ushort localPort);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern GGPOErrorCode ggpo_add_player(IntPtr session, ref GGPOPlayer player, out int handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern GGPOErrorCode ggpo_start_synctest(out IntPtr session, ref GGPOSessionCallbacks callbacks,
            [MarshalAs(UnmanagedType.LPStr)] string game, int num_players, int input_size, int frames);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern GGPOErrorCode ggpo_start_spectating(out IntPtr session, ref GGPOSessionCallbacks callbacks,
            [MarshalAs(UnmanagedType.LPStr)] string game, int num_players, int input_size, ushort local_port,
            [MarshalAs(UnmanagedType.LPStr)] string host_ip, ushort host_port);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern GGPOErrorCode ggpo_close_session(IntPtr session);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern GGPOErrorCode ggpo_set_frame_delay(IntPtr session, int player, int frame_delay);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern GGPOErrorCode ggpo_set_input_predictor(IntPtr session, IntPtr predict);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern GGPOErrorCode ggpo_idle(IntPtr session, int timeout);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern GGPOErrorCode ggpo_add_local_input(IntPtr session, int player, ref ushort values, int size);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern GGPOErrorCode ggpo_synchronize_input(IntPtr session, [Out] ushort[] values, int size, out int disconnect_flags);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern GGPOErrorCode ggpo_disconnect_player(IntPtr session, int player);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern GGPOErrorCode ggpo_advance_frame(IntPtr session);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern GGPOErrorCode ggpo_get_network_stats(IntPtr session, int player, out GGPONetworkStats stats);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern GGPOErrorCode ggpo_set_disconnect_timeout(IntPtr session, int timeout);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern GGPOErrorCode ggpo_set_disconnect_notify_start(IntPtr session, int timeout);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern void ggpo_log(IntPtr session, [MarshalAs(UnmanagedType.LPStr)] string fmt, [MarshalAs(UnmanagedType.LPStr)] string arg);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern void ggpo_logv(IntPtr session, [MarshalAs(UnmanagedType.LPStr)] string fmt, IntPtr args);
    }
}