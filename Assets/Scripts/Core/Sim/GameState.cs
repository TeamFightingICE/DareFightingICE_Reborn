// GameState.cs
// The serializable state of a match 
// Everything that influences the future of the simulation is here 


using System;
using System.Text.RegularExpressions;



namespace DFIR.Core.Sim
{
    public sealed class Fighter
    {
        public int CharacterId;

        // Center body 
        public int X;
        // Distance from the floor 
        public int Y;
        public int VelX;
        public int VelY;
        // racing right is +1 and facing left is -1 
        public int Facing;
        public int Health;

        public FighterAction Action;
        public int ActionFrame;
        public int MoveId;
        public int MoveFrame;
        public bool MoveConnected;
        public bool MoveParried;
        public int Meter;
        public bool ParryLow;

        public bool Airborne;
        public bool AirAttackUsed;
        public bool Crouching;
        public int JumpDirection;
        public int LandingRecovery;

        public int HitstunRemaining;
        public int BlockstunRemaining;
        public bool IsKO;

        public int ComboCount;
        public int ComboDamage;
        public int JuggleCount;

        public int PushbackRemaining;
        // Pushback on a character against the wall that gets used on attacker  
        public bool PushbackTransfers;
        public int PendingThrowDamage;
        public int GrabFrame;
        public int ThrowInvulnerable;

        public readonly ushort[] InputHistory = new ushort[SimConstants.InputHistoryLength];
        public int HistoryHead;
        public ushort BufferedButtons;
        public int BufferTimer;

        // Effects info for the view
        public int HitSerial;
        public int LastHitX;
        public int LastHitY;
        public bool LastHitBlocked;
        public HitStrength LastHitStrength;
        public int LastHitDamage;
        public int ParrySerial;
        public int LastParryX;
        public int LastParryY;

        public ushort CurrentInput => InputHistory[HistoryHead];

        public ushort InputAt(int framesSince)
        {
            int n = SimConstants.InputHistoryLength;
            return InputHistory[((HistoryHead - framesSince) % n + n) % n];
        }

        internal void Write(StateWriter w)
        {
            w.Int(CharacterId);
            w.Int(X); w.Int(Y); w.Int(VelX); w.Int(VelY); w.Int(Facing); w.Int(Health);
            w.Byte((byte)Action); w.Int(ActionFrame); w.Int(MoveId); w.Int(MoveFrame); w.Bool(MoveConnected);
            w.Bool(MoveParried); w.Int(Meter); w.Bool(ParryLow);
            w.Bool(Airborne); w.Bool(AirAttackUsed); w.Bool(Crouching); w.Int(JumpDirection); w.Int(LandingRecovery);
            w.Int(HitstunRemaining); w.Int(BlockstunRemaining); w.Bool(IsKO);
            w.Int(ComboCount); w.Int(ComboDamage); w.Int(JuggleCount);
            w.Int(PushbackRemaining); w.Bool(PushbackTransfers); w.Int(PendingThrowDamage); w.Int(GrabFrame); w.Int(ThrowInvulnerable);
            for (int i = 0; i < InputHistory.Length; i++) w.UShort(InputHistory[i]);
            w.Int(HistoryHead); w.UShort(BufferedButtons); w.Int(BufferTimer);
            w.Int(HitSerial); w.Int(LastHitX); w.Int(LastHitY); w.Bool(LastHitBlocked);
            w.Byte((byte)LastHitStrength); w.Int(LastHitDamage);
            w.Int(ParrySerial); w.Int(LastParryX); w.Int(LastParryY);
        }

        internal void Read(StateReader r)
        {
            CharacterId = r.Int();
            X = r.Int(); Y = r.Int(); VelX = r.Int(); VelY = r.Int(); Facing = r.Int(); Health = r.Int();
            Action = (FighterAction)r.Byte(); ActionFrame = r.Int(); MoveId = r.Int(); MoveFrame = r.Int(); MoveConnected = r.Bool();
            MoveParried = r.Bool(); Meter = r.Int(); ParryLow = r.Bool();
            Airborne = r.Bool(); AirAttackUsed = r.Bool(); Crouching = r.Bool(); JumpDirection = r.Int(); LandingRecovery = r.Int();
            HitstunRemaining = r.Int(); BlockstunRemaining = r.Int(); IsKO = r.Bool();
            ComboCount = r.Int(); ComboDamage = r.Int(); JuggleCount = r.Int();
            PushbackRemaining = r.Int(); PushbackTransfers = r.Bool(); PendingThrowDamage = r.Int(); GrabFrame = r.Int(); ThrowInvulnerable = r.Int();
            for (int i = 0; i < InputHistory.Length; i++) InputHistory[i] = r.UShort();
            HistoryHead = r.Int(); BufferedButtons = r.UShort(); BufferTimer = r.Int();
            HitSerial = r.Int(); LastHitX = r.Int(); LastHitY = r.Int(); LastHitBlocked = r.Bool();
            LastHitStrength = (HitStrength)r.Byte(); LastHitDamage = r.Int();
            ParrySerial = r.Int(); LastParryX = r.Int(); LastParryY = r.Int();
            if (HistoryHead < 0 || HistoryHead >= InputHistory.Length) throw new System.FormatException("Bad history head");
            if (!Characters.IsValid(CharacterId)) throw new System.FormatException("Bad character ID");
        }
    }

    public sealed class Projectile
    {
        public bool Active;
        public int MoveId;
        public int X;
        public int Y;
        public int VelX;
        public int VelY;
        public int Age;

        public int Facing => VelX >= 0 ? 1 : -1;

        internal void Write(StateWriter w)
        {
            w.Bool(Active); w.Int(MoveId); w.Int(X); w.Int(Y); w.Int(VelX); w.Int(VelY); w.Int(Age);
        }

        internal void Read(StateReader r)
        {
            Active = r.Bool(); MoveId = r.Int(); X = r.Int(); Y = r.Int(); VelX = r.Int(); VelY = r.Int(); Age = r.Int();
        }
    }

    public sealed class GameState
    {
        // "DFIR
        const int FormatTag = 0x52494644;
        const int FormatVersion = 2;

        public int Frame;
        public MatchPhase Phase;
        public int PhaseFrame;
        // Round 1, 2, or 3
        public int RoundIndex;
        // Frames left in round
        public int RoundTimer;
        public readonly Outcome[] RoundWinners = new Outcome[SimConstants.RoundsPerMatch];
        public readonly RoundEndCause[] RoundCause = new RoundEndCause[SimConstants.RoundsPerMatch];
        public readonly int[] RoundWins = new int[2];
        public readonly Fighter[] Fighters = { new Fighter(), new Fighter() };
        public readonly Projectile[] Projectiles = { new Projectile(), new Projectile() };
        public int CameraX;
        public int Hitstop;
        public uint RngState;
        public int StartHealth;
        public int StartMeter;
        public int ClashSerial;
        public int ClashX;
        public int ClashY;

        internal GameState() { }

        // Helpers for HUD 

        public int RemainingSeconds => (RoundTimer + SimConstants.FramesPerSecond - 1) / SimConstants.FramesPerSecond;

        public Outcome MatchWinner
        {
            get
            {
                if (Phase != MatchPhase.MatchOver && Phase != MatchPhase.Finished) return Outcome.None;
                if (RoundWins[0] > RoundWins[1]) return Outcome.P1;
                if (RoundWins[1] > RoundWins[0]) return Outcome.P2;
                return Outcome.Draw;
            }
        }

        public int ComboCountFor(int attacker) => Fighters[1 - attacker].ComboCount;

        public FightAnnouncement Announcement
        {
            get
            {
                switch (Phase)
                {
                    case MatchPhase.RoundIntro:
                        return PhaseFrame < SimConstants.RoundStartFrames ? FightAnnouncement.RoundStart : FightAnnouncement.Fight;
                    case MatchPhase.Fighting:
                        return PhaseFrame < SimConstants.FightCueFrames ? FightAnnouncement.Fight : FightAnnouncement.None;
                    case MatchPhase.RoundOver:
                        if (PhaseFrame >= SimConstants.RoundWinnerFrames) return FightAnnouncement.RoundWinner;
                        switch (RoundCause[RoundIndex])
                        {
                            case RoundEndCause.DoubleKO: return FightAnnouncement.DoubleKO;
                            case RoundEndCause.Timeout: return FightAnnouncement.TimeOver;
                            default: return FightAnnouncement.KO;
                        }
                    case MatchPhase.MatchOver:
                    case MatchPhase.Finished:
                        return FightAnnouncement.MatchWinner;
                }
                return FightAnnouncement.None;
            }
        }

        // Serialization

        internal void Write(StateWriter w)
        {
            w.Int(FormatTag); w.Int(FormatVersion);
            w.Int(Frame); w.Byte((byte)Phase); w.Int(PhaseFrame); w.Int(RoundIndex); w.Int(RoundTimer);
            for (int i = 0; i < RoundWinners.Length; i++) { w.Byte((byte)RoundWinners[i]); w.Byte((byte)RoundCause[i]); }
            w.Int(RoundWins[0]); w.Int(RoundWins[1]);
            Fighters[0].Write(w); Fighters[1].Write(w);
            Projectiles[0].Write(w); Projectiles[1].Write(w);
            w.Int(CameraX); w.Int(Hitstop); w.UInt(RngState); w.Int(StartHealth); w.Int(StartMeter);
            w.Int(ClashSerial); w.Int(ClashX); w.Int(ClashY);
        }

        internal void Read(StateReader r)
        {
            if (r.Int() != FormatTag || r.Int() != FormatVersion) throw new System.FormatException(" Not a DareFightingICE Reborn save state");
            Frame = r.Int(); Phase = (MatchPhase)r.Byte(); PhaseFrame = r.Int(); RoundIndex = r.Int(); RoundTimer = r.Int();
            for (int i = 0; i < RoundWinners.Length; i++) { RoundWinners[i] = (Outcome)r.Byte(); RoundCause[i] = (RoundEndCause)r.Byte(); }
            RoundWins[0] = r.Int(); RoundWins[1] = r.Int();
            Fighters[0].Read(r); Fighters[1].Read(r);
            Projectiles[0].Read(r); Projectiles[1].Read(r);
            CameraX = r.Int(); Hitstop = r.Int(); RngState = r.UInt(); StartHealth = r.Int(); StartMeter = r.Int();
            ClashSerial = r.Int(); ClashX = r.Int(); ClashY = r.Int();
            r.ExpectEnd();
            if (RoundIndex < 0 || RoundIndex >= SimConstants.RoundsPerMatch) throw new System.FormatException("Incorrect round index");
        }
    }
}