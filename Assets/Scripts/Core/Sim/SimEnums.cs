// SimEnums.cs
// Holds various enums used by the game 

namespace DFIR.Core.Sim
{
    public enum MatchPhase : byte
    {
        RoundIntro = 0,
        Fighting = 1, 
        RoundOver = 2, 
        MatchOver = 3,
        Finished = 4, 
    }
    public enum Outcome : byte
    {
        None = 0, 
        P1 = 1, 
        P2 = 2, 
        Draw = 3,
    }
    public enum RoundEndCause : byte
    {
        None = 0, 
        KO = 1, 
        DoubleKO = 2, 
        Timeout = 3,
    }
    public enum FighterAction : byte
    {
        Idle = 0, 
        WalkForward = 1, 
        WalkBackward = 2, 
        Crouch = 3, 
        Prejump = 4, 
        Jump = 5, 
        Landing = 6, 
        Attack = 7, 
        Hitstun = 8, 
        Blockstun = 9, 
        Launched = 10, 
        Knockdown = 11, 
        WakeUp = 12, 
        BeingThrown = 13, 
        KO = 14, 
        Win = 15, 
        TimeLose = 16,
        Parry = 17, 
    }

    public enum GuardType : byte
    {
        Mid = 0, 
        High = 1, 
        Low = 2, 
        Overhead = 3, 
        Unblockable = 4, 
    }

    public enum MoveType : byte
    {
        Normal = 0, 
        Special = 1, 
        Throw = 2, 
    }
    
    public enum Stance : byte
    {
        Standing = 0, 
        Crouching = 1, 
        Air = 2, 
    }
    
    public enum AttackButton : byte
    {
        Punch = 0, 
        Kick = 1, 
        Super = 2,
    }

    public enum NormalDirection : byte
    {
        Neutral = 0, 
        Forward = 1, 
        Back = 2, 
        Up = 3, 
        Down = 4, 
    }

    public enum MotionType : byte
    {
        None = 0, 
        // Quarter Circle Forward = down, down forward, forward 
        QCF = 1, 
        // Dragon Punch = name used for forward, down, down forward  
        DP = 2,
        // Quarter Circle Back = down, down back, back 
        QCB = 3,
    }

    public enum HitStrength : byte
    {
        Light = 0, 
        Heavy = 1, 
        Special = 2, 
        Throw = 3, 
    }

    public enum BoxType : byte
    {
        Push = 0, 
        Hurt = 1, 
        Hit = 2, 
        Throw = 3, 
        Projectile = 4, 
    }

    public enum FightAnnouncement : byte
    {
        None = 0, 
        RoundStart = 1, 
        Fight = 2, 
        KO = 3, 
        DoubleKO = 4, 
        TimeOver = 5, 
        RoundWinner = 6, 
        MatchWinner = 7, 
    }
}