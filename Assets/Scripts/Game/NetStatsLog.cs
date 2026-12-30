// NetstatsLog.cs

using System.Globalization;
using System.IO;
using System.Text;
using DFIR.Core.Sim;
using DFIR.Netcode;
using UnityEngine;

namespace DFIR.Game
{
    public sealed class NetStatsLog
    {
        readonly string firstLine;
        readonly double start = Time.realtimeSinceStartupAsDouble;
        StringBuilder text;
        int lastFrame = -1;

        public NetStatsLog(string firstLine) { this.firstLine = firstLine; }
        public static bool ValidPing(int ms) => ms >= 0 && ms <= 30000;

        public void Sample(int frame, ISession session)
        {
            if (frame == lastFrame || frame % SimConstants.FramesPerSecond != 0 || session.Status == SessionStatus.Synchronizing) return;
            lastFrame = frame;
            if (text == null)
            {
                text = new StringBuilder();
                text.Append(firstLine).AppendLine();
                text.AppendLine("time_s,frame,ping_ms,kbps_sent,send_queue,recv_queue,local_frames_behind,remote_frames_behind,rollbacks,last_rollback_frames");
            }
            var st = session.Stats;
            if (!ValidPing(st.PingMs)) st.PingMs = -1;
            text.Append((Time.realtimeSinceStartupAsDouble - start).ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
                .Append(frame).Append(',').Append(st.PingMs).Append(',').Append(st.KbpsSent).Append(',')
                .Append(st.SendQueue).Append(',').Append(st.RecvQueue).Append(',').Append(st.LocalFramesBehind).Append(',')
                .Append(st.RemoteFramesBehind).Append(',').Append(st.RollbackCount).Append(',').Append(st.LastRollbackFrames).AppendLine();
        }
        public void SaveNextTo(string replayPath)
        {
            if (text != null) File.WriteAllText(Path.ChangeExtension(replayPath, null) + ".netstats.csv", text.ToString());
        }
    }
}