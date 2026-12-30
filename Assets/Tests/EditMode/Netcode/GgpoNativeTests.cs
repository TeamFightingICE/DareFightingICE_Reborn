// GgpoNativeTests.cs
// The P/Invoke layer matches GGPO.dll: struct layouts, exported symbols, and the upstream
// behaviour the session classes rely on (an all-local P2P session never starts running).

using System;
using System.Runtime.InteropServices;
using DFIR.Netcode;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class GgpoNativeTests
    {
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr GetModuleHandleW(string name);

        [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);

        [Test]
        public void StructLayoutsMatchGgponetH()
        {
            Assert.AreEqual(48, Marshal.SizeOf(typeof(GGPOPlayer)));
            Assert.AreEqual(12, (int)Marshal.OffsetOf(typeof(GGPOPlayer), "ip_address"));
            Assert.AreEqual(44, (int)Marshal.OffsetOf(typeof(GGPOPlayer), "port"));
            Assert.AreEqual(16, Marshal.SizeOf(typeof(GGPOEvent)));
            Assert.AreEqual(24, Marshal.SizeOf(typeof(GGPONetworkStats)));
            Assert.AreEqual(7 * IntPtr.Size, Marshal.SizeOf(typeof(GGPOSessionCallbacks)));
        }

        [Test]
        public void EveryHeaderFunctionIsExported()
        {
            // Loads the DLL through the DllImport path; a null session is rejected safely.
            Assert.AreEqual(GGPOErrorCode.GGPO_ERRORCODE_INVALID_SESSION, GgpoNative.ggpo_idle(IntPtr.Zero, 0));
            IntPtr module = GetModuleHandleW("GGPO.dll");
            Assert.AreNotEqual(IntPtr.Zero, module);
            string[] names =
            {
                "ggpo_start_session", "ggpo_add_player", "ggpo_start_synctest", "ggpo_start_spectating",
                "ggpo_close_session", "ggpo_set_frame_delay", "ggpo_idle", "ggpo_add_local_input",
                "ggpo_synchronize_input", "ggpo_disconnect_player", "ggpo_advance_frame",
                "ggpo_get_network_stats", "ggpo_set_disconnect_timeout", "ggpo_set_disconnect_notify_start",
                "ggpo_log", "ggpo_logv",
            };
            foreach (var n in names) Assert.AreNotEqual(IntPtr.Zero, GetProcAddress(module, n), n);
        }

        [Test]
        public void NullSessionCallsAreRejected()
        {
            ushort v = 0;
            Assert.AreEqual(GGPOErrorCode.GGPO_ERRORCODE_INVALID_SESSION, GgpoNative.ggpo_add_local_input(IntPtr.Zero, 1, ref v, 2));
            Assert.AreEqual(GGPOErrorCode.GGPO_ERRORCODE_INVALID_SESSION, GgpoNative.ggpo_advance_frame(IntPtr.Zero));
            Assert.AreEqual(GGPOErrorCode.GGPO_ERRORCODE_INVALID_SESSION, GgpoNative.ggpo_close_session(IntPtr.Zero));
            Assert.AreEqual(GGPOErrorCode.GGPO_ERRORCODE_INVALID_SESSION, GgpoNative.ggpo_synchronize_input(IntPtr.Zero, new ushort[2], 4, out _));
            Assert.AreEqual(GGPOErrorCode.GGPO_ERRORCODE_INVALID_SESSION, GgpoNative.ggpo_get_network_stats(IntPtr.Zero, 1, out _));
        }

        [Test]
        public void AllLocalP2PSessionNeverRuns()
        {
            // Documents why GgpoSession.CreateLocal uses a relay peer: with zero remote endpoints
            // Peer2PeerBackend never leaves _synchronizing (p2p.cpp CheckInitialSync).
            int port = NetUtil.FindFreeUdpPort(); // also initialises Winsock
            var cb = GgpoSessionBase.Callbacks;
            Assert.AreEqual(GGPOErrorCode.GGPO_OK, GgpoNative.ggpo_start_session(out IntPtr s, ref cb, "DFIR", 2, 2, (ushort)port));
            try
            {
                var p1 = GGPOPlayer.Local(1);
                var p2 = GGPOPlayer.Local(2);
                Assert.AreEqual(GGPOErrorCode.GGPO_OK, GgpoNative.ggpo_add_player(s, ref p1, out int h1));
                Assert.AreEqual(GGPOErrorCode.GGPO_OK, GgpoNative.ggpo_add_player(s, ref p2, out int h2));
                Assert.AreEqual(1, h1);
                Assert.AreEqual(2, h2);
                for (int i = 0; i < 50; i++) GgpoNative.ggpo_idle(s, 0);
                ushort input = 0;
                Assert.AreEqual(GGPOErrorCode.GGPO_ERRORCODE_NOT_SYNCHRONIZED, GgpoNative.ggpo_add_local_input(s, h1, ref input, 2));
            }
            finally
            {
                GgpoNative.ggpo_close_session(s);
            }
        }
    }
}
