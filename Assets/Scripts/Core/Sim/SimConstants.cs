// SimConstants.cs
// Contains various constants used by the game

namespace DFIR.Core.Sim
{
    public static class SimConstants
    {
        // Time Rules 


        public const int FramesPerSecond = 60;
        // 60 seconds per round 
        public const int RoundFrames = 60 * FramesPerSecond;
        public const int RoundsPerMatch = 3;
        public const int RoundIntroFrames = 100;
        public const int RoundStartFrames = 60;
        public const int RoundOutroFrames = 150;
        public const int RoundWinnerFrames = 70;
        public const int MatchOverFrames = 180;
        // Frames into RoundOver before win state
        public const int WinPauseFrames = 40;
        // Frames at the start during the FIGHT message
        public const int FightCueFrames = 30;

        // Gamespace Rules


        public const int SubPixelsPerPixel = 100;
        public const int GroundY = 0;
        public const int StageWidth = 1920 * SubPixelsPerPixel;
        public const int StageCenter = StageWidth / 2;
        public const int CameraViewWidth = 960 * SubPixelsPerPixel;
        public const int CameraViewHeight = 540 * SubPixelsPerPixel;
        public const int CameraHalfWidth = CameraViewWidth / 2;
        public const int CameraMinX = CameraHalfWidth;
        public const int CameraMaxX = StageWidth - CameraHalfWidth;
        // The closest distance that a fighter can get to camera edge
        public const int EdgeMargin = 30 * SubPixelsPerPixel;
        // Largest distance between the two fighters 
        public const int MaxFighterSeparation = CameraViewWidth - EdgeMargin * 2;
        // Distance away from center where the players start 
        public const int StartOffsetX = 150 * SubPixelsPerPixel;
        // Projectiles that are this far offscreen will vanish 
        public const int ProjectileCullMargin = 120 * SubPixelsPerPixel;

        // Fighter Rules
        public const int MaxHealth = 400;
        public const int MaxMeter = 300;
        // Ground speed lost per frame during moves
        public const int Friction = 1 * SubPixelsPerPixel;
        public const int InputHistoryLength = 32;
        // The number of frames that the game will buffer button inputs 
        public const int ButtonFrameBuffer = 4;
        public const int PreJumpFrames = 4;
        public const int LandingFrames = 3;
        public const int ThrowFrames = 12;
        // Frames that the player has to tech a throw after being thrown (teching a throw means pressing the throw button to avoid being thrown)
        public const int ThrowTechFrames = 4;
        // Time that the player is invulnerable after being thrown
        public const int ThrowInvulnerableFrames = 2;
        public const int ThrowTechStun = 14;
        public const int ThrowTechPushback = 80 * SubPixelsPerPixel;
        public const int ThrowLaunchVerticalVelocity = 1000;
        public const int KOHitstopFrames = 20;
        //Max amount of hits that can be juggled in the air 
        public const int MaxJuggleHits = 2;
        public const int DefaultLaunchVerticalVelocity = 1000;
        public const int LaunchHorizontalVelocity = 400;
        // Combo scaling is the amount of damage reduction applied to each hit in a combo after the first hit. max(Min, 100 - Scaling * (comboCount - 1)))
        public const int ComboScaling = 10;
        public const int ComboScalingMin = 30;
        // Frame pushback slide = remaining / divisor
        public const int PushbackDivisor = 3;
        public const int PushbackMin = 100;

        // Parry Rules

        // Parry window is the amount of time the game allows a parry to be successful after an attack is initiated
        public const int ParryWindowFrames = 10;
        // Parry whiff recovery is the amount of time the game waits after a parry attempt that misses before allowing the player to act again
        public const int ParryWhiffRecovery = 10;
        // Parry hitstop is the amount of time the game freezes when a parry is successful
        public const int ParryHitstop = 16;
        public const int ParryMeterGain = 10;

    }
}