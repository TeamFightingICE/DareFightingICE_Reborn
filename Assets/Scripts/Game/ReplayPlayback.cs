// ReplayPlayback.cs

using DFIR.Core.Replay;
using DFIR.Core.Sim;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DFIR.Game
{
    public sealed class ReplayPlayback
    {
        static readonly float[] Speeds = { 0.25f, 0.5f, 1f, 2f, 4f };
        const double TickSeconds = 1.0 / SimConstants.FramesPerSecond;
        const int MaxCatchUpTicks = 16;
        const int SeekFrames = 5 * SimConstants.FramesPerSecond;

        readonly ReplayPlayer player;
        int speed = 2;

        double accumulator;

        public ReplayPlayback(ReplayPlayer player) { this.player = player; }

        public FightGame Game => player.Game as FightGame;
        public bool Paused { get; private set; }
        public bool Update(float deltaTime, FightHud hud, System.Action clearEffects)
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.spaceKey.wasPressedThisFrame) Paused = !Paused;
                if (kb.periodKey.wasPressedThisFrame && Paused) player.StepForward();
                if (kb.leftBracketKey.wasPressedThisFrame) speed = Mathf.Max(0, speed - 1);
                if (kb.rightBracketKey.wasPressedThisFrame) speed = Mathf.Min(Speeds.Length - 1, speed + 1);
                if (kb.leftArrowKey.wasPressedThisFrame) { player.SeekTo(player.Frame - SeekFrames); clearEffects(); accumulator = 0; }
                if (kb.rightArrowKey.wasPressedThisFrame) { player.SeekTo(player.Frame + SeekFrames); clearEffects(); accumulator = 0; }
                if (kb.rKey.wasPressedThisFrame) { player.Restart(); clearEffects(); accumulator = 0; }
            }
            if (MenuNav.BackPressed()) return false;

            if (!Paused && !player.IsAtEnd)
            {
                accumulator += deltaTime * Speeds[speed];
                if (accumulator > MaxCatchUpTicks * TickSeconds) accumulator = MaxCatchUpTicks * TickSeconds;
                while (accumulator >= TickSeconds && !player.IsAtEnd)
                {
                    accumulator -= TickSeconds;
                    player.StepForward();
                }
            }
            else accumulator = 0;

            string x = Speeds[speed].ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            hud.SetInfo($"REPLAY  {Clock(player.Frame)} / {Clock(player.FrameCount)}  x{x}{(Paused ? "  PAUSED" : "")}{(player.IsAtEnd ? "  END" : "")}" +
                        "      SPACE PAUSE   . STEP   [ ] SPEED   ARROWS SEEK 5S   R RESTART   ESC BACK");
            if (player.DesyncDetected)
                hud.SetStatus($"REPLAY OUT OF SYNC FROM FRAME {player.FirstDesyncFrame}", new Color(1f, 0.35f, 0.3f));
            return true;
        }

        static string Clock(int frames)
        {
            int s = frames / SimConstants.FramesPerSecond;
            return (s / 60).ToString("00") + ":" + (s % 60).ToString("00");
        }
    }
}
