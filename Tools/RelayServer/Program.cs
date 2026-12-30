// Program.cs
// Console hosts the room /relay server for the game
// Run on a third pc 

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using DFIR.Netcode.Relay;

namespace DFIR.RelayHost
{
    static class Program
    {
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

        static int Main(string[] args)
        {
            int port = RelayProtocol.DefaultServerPort, seed = 0;
            int rtt = 0, jitter = 0, lossPermille = 0;
            bool force = false;
            string logDir = Path.Combine(Directory.GetCurrentDirectory(), "relay-logs");
            NetworkProfile preset = null;

            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i].ToLowerInvariant();
                    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("missing value after " + a);
                    switch (a)
                    {
                        case "--port": port = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--rtt": case "--ping": rtt = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--jitter": jitter = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--loss":
                            double loss = double.Parse(Next(), CultureInfo.InvariantCulture);
                            if (!double.IsFinite(loss) || loss < 0) throw new ArgumentException("--loss must be a percentage of 0 or more");
                            lossPermille = NetworkProfile.LossPercentToPermille(loss);
                            break;
                        case "--profile":
                            string name = Next().ToUpperInvariant();
                            foreach (var p in NetworkProfile.Presets) if (p.Name == name) preset = p.Profile;
                            if (preset == null) throw new ArgumentException("unknown profile " + name + " (NONE, GOOD, AVERAGE, POOR, BAD)");
                            break;
                        case "--force": force = true; break;
                        case "--seed": seed = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                        case "--log": logDir = Path.GetFullPath(Next()); break;
                        case "-h": case "--help": case "/?": PrintUsage(); return 0;
                        default: throw new ArgumentException("unknown option " + args[i]);
                    }
                }
            }
            catch (Exception e) when (e is ArgumentException || e is FormatException || e is OverflowException)
            {
                Console.Error.WriteLine("Error: " + e.Message);
                PrintUsage();
                return 2;
            }

            var profile = preset ?? new NetworkProfile(rtt, jitter, lossPermille);
            RelayServer server;
            try
            {
                server = new RelayServer(port, profile, force, seed, logDir, log: Log);
            }
            catch (Exception e) when (e is SocketException || e is ArgumentOutOfRangeException)
            {
                Console.Error.WriteLine("Error: cannot open UDP port " + port + ": " + e.Message);
                return 1;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Console.Error.WriteLine("Error: cannot create the log folder " + logDir + ": " + e.Message);
                return 1;
            }
            bool windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
            if (windows) timeBeginPeriod(1);
            Console.WriteLine("DareFightingIce Reborn room / relay server");
            Console.WriteLine("  UDP port      : " + server.Port);
            Console.WriteLine("  this PC       : " + string.Join("   ", LocalAddresses()));
            Console.WriteLine("  simulation    : " + profile.Describe() + (force ? "  (forced on every room)" : "  (default; hosts may pick a preset)"));
            Console.WriteLine("  seed          : " + server.ServerSeed);
            Console.WriteLine("  logs          : " + logDir);
            Console.WriteLine("In the game: ONLINE > CONNECTION: SERVER, SERVER ADDRESS = one of the addresses above. Ctrl+C stops.");
            Console.WriteLine();

            var quit = new ManualResetEventSlim(false);
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.Set(); };
            try
            {
                while (!quit.IsSet)
                {
                    server.WaitForTraffic(5);
                    server.Poll();
                }
            }
            finally
            {
                server.Dispose();
                if (windows) timeEndPeriod(1);
                Log("server stopped");
            }
            return 0;
        }

        static void Log(string message) =>
            Console.WriteLine(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + message);

        static List<string> LocalAddresses()
        {
            var list = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork) list.Add(ua.Address.ToString());
                }
            }
            catch (NetworkInformationException) { }
            if (list.Count == 0) list.Add("(unknown)");
            return list;
        }

        static void PrintUsage()
        {
            Console.WriteLine("Usage: DfirRelayServer [--port 7100] [--rtt MS] [--jitter MS] [--loss PERCENT] [--profile NONE|GOOD|AVERAGE|POOR|BAD]");
            Console.WriteLine("                       [--force] [--seed N] [--log DIR]");
            Console.WriteLine("  --rtt/--jitter/--loss  simulated conditions for relayed matches (default: none)");
            Console.WriteLine("  --force                ignore the host's choice; every room uses these conditions");
            Console.WriteLine("Presets (ping / jitter / loss): GOOD +40/4/0%  AVERAGE +90/10/0.5%  POOR +160/25/2%  BAD +250/45/5%");
        }
    }
}
