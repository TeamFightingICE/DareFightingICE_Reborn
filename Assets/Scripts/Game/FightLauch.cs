// FightLauch.cs 

using System;
using System.Globalization;

namespace DFIR.Game
{
    public enum FightMode { LocalVersus, Replay, Netplay, SyncTest, Training }

    public enum ControlDevice { KeyboardWasd, KeyboardArrow, Gamepad1, Gamepad2 }

    public sealed class PlayerSetup
    {
        public int Character;
        public string Ai;
        public ControlDevice Device;
        public bool IsHuman => string.IsNullOrEmpty(Ai);

        public PlayerSetup(ControlDevice device) { Device = device; }

        public static string DeviceLabel(ControlDevice device)
        {
            switch (device)
            {
                case ControlDevice.KeyboardWasd: return "KEYBOARD (WASD)";
                case ControlDevice.KeyboardArrow: return "KEYBOARD (ARROW)";
                case ControlDevice.Gamepad1: return "GAMEPAD 1";
                default: return "GAMEPAD 2";
            }
        }
    }

    public sealed class NetplayLaunch
    {
        public const int DefaultFrameDelay = 2;
        public static readonly NetplayLaunch Default = new NetplayLaunch(0, 7000, "127.0.0.1", 7001, DefaultFrameDelay, DFIR.Core.Prediction.PredictorType.Standard,
                                                                         "", null, false, "");
        public readonly int LocalPlayer;
        public readonly int LocalPort, RemotePort, FrameDelay;
        public readonly string RemoteHost;
        public readonly DFIR.Core.Prediction.PredictorType Prediction;
        public readonly string Opponent;
        public readonly DFIR.Core.Sim.MatchSettings Settings;
        public readonly bool FromLobby;
        public readonly string Description;

        public NetplayLaunch(int localPlayer, int localPort, string remoteHost, int remotePort, int frameDelay,
                             DFIR.Core.Prediction.PredictorType prediction, string opponent,
                             DFIR.Core.Sim.MatchSettings settings, bool fromLobby, string description)
        {
            LocalPlayer = localPlayer; LocalPort = localPort; RemoteHost = remoteHost ?? ""; RemotePort = remotePort;
            FrameDelay = frameDelay; Prediction = prediction; Opponent = opponent ?? ""; Settings = settings;
            FromLobby = fromLobby; Description = description ?? "";
        }
    }

    public static class FightLaunch
    {
        public static readonly int[] RepeatCounts = { 1, 2, 3, 5, 10, 30, 50, 100 };
        public static FightMode Mode = FightMode.LocalVersus;

        public static readonly PlayerSetup[] Players =
        {
            new PlayerSetup(ControlDevice.KeyboardWasd),
            new PlayerSetup(ControlDevice.KeyboardArrow),
        };

        public static readonly PlayerSetup TrainingPlayer = new PlayerSetup(ControlDevice.KeyboardWasd);
        public const int TrainingDummy = DFIR.Core.Sim.Characters.Zen;
        public static bool SelectForTraining;
        public static int MatchCount = 1;
        public static string ReplayPath = "";

        public static NetplayLaunch Net { get; private set; } = NetplayLaunch.Default;

        public static int SyncTestDistance = 2;
        public static bool HasPending { get; private set; }
        static bool commandLineRead;
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Mode = FightMode.LocalVersus;
            ResetPlayer(Players[0], ControlDevice.KeyboardWasd);
            ResetPlayer(Players[1], ControlDevice.KeyboardArrow);
            ResetPlayer(TrainingPlayer, ControlDevice.KeyboardWasd);
            SelectForTraining = false;
            MatchCount = 1;
            ReplayPath = "";
            Net = NetplayLaunch.Default;
            SyncTestDistance = 2;
            HasPending = false;
            commandLineRead = false;
        }

        static void ResetPlayer(PlayerSetup player, ControlDevice device)
        {
            player.Character = 0;
            player.Ai = null;
            player.Device = device;
        }

        public static void StartLocalVersus()
        {
            Mode = FightMode.LocalVersus;
            HasPending = true;
        }

        public static void StartTraining()
        {
            Mode = FightMode.Training;
            HasPending = true;
        }

        public static void StartReplay(string path)
        {
            Mode = FightMode.Replay;
            ReplayPath = path ?? "";
            HasPending = true;
        }

        public static void StartNetplay(int localPlayer, int localPort, string remoteHost, int remotePort, int frameDelay,
                                        DFIR.Core.Sim.MatchSettings settings = null, bool fromLobby = false, string description = null,
                                        DFIR.Core.Prediction.PredictorType prediction = DFIR.Core.Prediction.PredictorType.Standard,
                                        string opponent = null)
        {
            Net = new NetplayLaunch(localPlayer, localPort, remoteHost, remotePort, frameDelay, prediction, opponent, settings, fromLobby, description ?? "DIRECT " + remoteHost + ":" + remotePort);
            Mode = FightMode.Netplay;
            HasPending = true;
        }

        public static void StartSyncTest(int checkDistance)
        {
            Mode = FightMode.SyncTest;
            SyncTestDistance = checkDistance;
            HasPending = true;
        }

        public static void Consume()
        {
            HasPending = false;
            Net = NetplayLaunch.Default;
        }

        public static bool TryReadCommandLine(out string error)
        {
            error = null;
            if (commandLineRead) return false;
            commandLineRead = true;

            string[] args;
            try { args = Environment.GetCommandLineArgs(); }
            catch { return false; }
            return TryParse(args, out error);
        }

        const int MaxFrames = DFIR.Netcode.GgpoNative.GGPO_MAX_PREDICTION_FRAMES;

        public static bool TryParse(string[] args, out string error)
        {
            error = null;
            var prediction = DFIR.Core.Prediction.PredictorType.Standard;
            string opponent = "";
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "-prediction", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length || !DFIR.Core.Prediction.InputPredictors.TryParse(args[i + 1], out prediction) ||
                        prediction == DFIR.Core.Prediction.PredictorType.Character)
                    { error = "USAGE: -prediction <STANDARD|PLAYER|PLAYER+CHARACTER> [opponent]"; return false; }
                    if (i + 2 < args.Length && !IsFlag(args[i + 2])) opponent = args[i + 2];
                }
            }
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "-netplay", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 3 >= args.Length) { error = "USAGE: -netplay <1|2> <localPort> <host:port> [delay]"; return false; }
                    if (!TryInt(args[i + 1], 1, 2, out int player)) { error = "NETPLAY: PLAYER MUST BE 1 OR 2"; return false; }
                    if (!TryInt(args[i + 2], 1, 65535, out int localPort)) { error = "NETPLAY: INVALID LOCAL PORT"; return false; }
                    string remote = args[i + 3];
                    int colon = remote.IndexOf(':');
                    if (colon <= 0 || !TryInt(remote.Substring(colon + 1), 1, 65535, out int remotePort)) { error = "NETPLAY: INVALID REMOTE PORT"; return false; }
                    int delay = NetplayLaunch.DefaultFrameDelay;
                    if (i + 4 < args.Length && !IsFlag(args[i + 4]) && !TryInt(args[i + 4], 0, MaxFrames, out delay))
                    { error = "NETPLAY: FRAME DELAY MUST BE 0.." + MaxFrames; return false; }
                    StartNetplay(player - 1, localPort, remote.Substring(0, colon), remotePort, delay, prediction: prediction, opponent: opponent);
                    return true;
                }
                if (string.Equals(args[i], "-synctest", StringComparison.OrdinalIgnoreCase))
                {
                    int distance = SyncTestDistance;
                    if (i + 1 < args.Length && !IsFlag(args[i + 1]) && !TryInt(args[i + 1], 1, MaxFrames, out distance)) { error = "SYNCTEST: INVALID DISTANCE"; return false; }
                    StartSyncTest(distance);
                    return true;
                }
            }
            return false;
        }

        static bool IsFlag(string arg) => arg.StartsWith("-", StringComparison.Ordinal);

        static bool TryInt(string s, int min, int max, out int value) =>
            int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
    }
}
