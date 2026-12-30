// FightGame.cs
// Deterministic fighting game simulation core
// Unity feeds it inputs and draws game state 


using System;
using System.Text.RegularExpressions;

namespace DFIR.Core.Sim
{
    public sealed partial class FightGame : IRollbackGame, DFIR.Core.Prediction.IPredictionGame
    {
        // Version of the DFIR (Major, Minor, Patch)
        // Netplay users must have the same DFIR version to ensure deterministic simulation
        // Replays are matched on the simulation fingerprint
        public const string DFIRVersion = "0.1.0";

        // simulation fingerprint replays are recorded to ensure deterministic playback
        public static string Fingerprint => SimFingerprint.Value;

        // combined version string for network play, includes DFIR version and simulation fingerprint
        public static string NetVersion => DFIRVersion + "-" + Fingerprint;

        const ushort ButtonMask = (ushort)(InputBits.Punch | InputBits.Kick | InputBits.Super | InputBits.Parry);
        const ushort SimInputMask = (ushort)(InputBits.Up | InputBits.Down | InputBits.Left | InputBits.Right) | ButtonMask;

        readonly GameState state = new GameState();
        readonly GameState loadScratch = new GameState();
        readonly MatchSettings settings;
        readonly StateWriter writer = new StateWriter(1024);

        FightGame(MatchSettings settings)
        {
            this.settings = settings;
        }

        public static FightGame Create(MatchSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (!Characters.IsValid(settings.P1Character)) throw new ArgumentOutOfRangeException(nameof(settings.P1Character), "Bad P1 character");
            if (!Characters.IsValid(settings.P2Character)) throw new ArgumentOutOfRangeException(nameof(settings.P2Character), "Bad P2 character");
            if (settings.StartHealth < 0) throw new ArgumentOutOfRangeException(nameof(settings.StartHealth), "Start health must be non-negative");
            var game = new FightGame(settings.Clone());
            game.InitMatch();
            return game;
        }

        public GameState State => state;

        public int SituationOf(int player) => DFIR.Core.Prediction.Situation.Of(state, player);

        public MatchSettings Settings => settings.Clone();

        public int Frame => state.Frame;

        public bool IsFinished => state.Phase == MatchPhase.Finished;

        // HUD helpers 
        public MatchPhase Phase => state.Phase;
        public int RoundIndex => state.RoundIndex;
        public int RemainingSeconds => state.RemainingSeconds;
        public Outcome MatchWinner => state.MatchWinner;
        public FightAnnouncement Announcement => state.Announcement;
        public Outcome RoundWinner(int round) => state.RoundWinners[round];
        public RoundEndCause RoundCause(int round) => state.RoundCause[round];
        public int RoundWins(int player) => state.RoundWins[player];

        // IRollbackGame implementation

        public void Step(ushort p1Input, ushort p2Input)
        {
            var s = state;
            if (s.Phase == MatchPhase.Finished)
            {
                s.Frame++;
                return;
            }

            bool frozen = s.Hitstop > 0;
            RecordInput(s.Fighters[0], InputUtil.SOCDClean((ushort)(p1Input & SimInputMask)), frozen);
            RecordInput(s.Fighters[1], InputUtil.SOCDClean((ushort)(p2Input & SimInputMask)), frozen);

            switch (s.Phase)
            {
                case MatchPhase.RoundIntro:
                    s.PhaseFrame++;
                    if (s.PhaseFrame >= SimConstants.RoundIntroFrames)
                        SetPhase(MatchPhase.Fighting);
                    break;
                case MatchPhase.Fighting:
                    if (settings.Training)
                    {
                        s.PhaseFrame++;
                        Simulate(true);
                        TrainingUpkeep();
                        break;
                    }
                    s.RoundTimer--;
                    s.PhaseFrame++;
                    Simulate(true);
                    CheckRoundEnd();
                    break;
                case MatchPhase.RoundOver:
                    s.PhaseFrame++;
                    Simulate(false);
                    if (s.PhaseFrame >= SimConstants.RoundOutroFrames)
                    {
                        if (s.RoundIndex < SimConstants.RoundsPerMatch - 1)
                        {
                            s.RoundIndex++;
                            StartRound();
                        }
                        else
                        {
                            SetPhase(MatchPhase.MatchOver);
                        }
                    }
                    break;
                case MatchPhase.MatchOver:
                    s.PhaseFrame++;
                    Simulate(false);
                    if (s.PhaseFrame >= SimConstants.MatchOverFrames)
                        SetPhase(MatchPhase.Finished);
                    break;
            }

            s.Frame++;
        }

        public byte[] SaveState()
        {
            writer.Reset();
            state.Write(writer);
            return writer.ToArray();
        }

        public void LoadState(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            // Validate the loaded state against the scratch buffer to ensure nothing leaves state half written 
            loadScratch.Read(new StateReader(data));
            state.Read(new StateReader(data));
        }

        public uint Checksum()
        {
            writer.Reset();
            state.Write(writer);
            return StateHash.Fnv1a(writer.Buffer, 0, writer.Length);
        }

        // Match Flow

        void InitMatch()
        {
            var s = state;
            s.Frame = 0;
            s.RoundIndex = 0;
            for (int i = 0; i < SimConstants.RoundsPerMatch; i++)
            {
                s.RoundWinners[i] = Outcome.None;
                s.RoundCause[i] = RoundEndCause.None;
            }
            s.RoundWins[0] = 0;
            s.RoundWins[1] = 0;
            s.RngState = (uint)settings.Seed ^ 0x9E3779B9u;
            if (s.RngState == 0) s.RngState = 1;
            s.StartHealth = settings.EffectiveStartHealth;
            s.StartMeter = settings.StartMeter < 0 ? 0 : settings.StartMeter > SimConstants.MaxMeter ? SimConstants.MaxMeter : settings.StartMeter;
            s.ClashSerial = 0;
            s.ClashX = 0;
            s.ClashY = 0;
            InitFighter(s.Fighters[0], settings.P1Character);
            InitFighter(s.Fighters[1], settings.P2Character);
            StartRound();
            if (settings.Training) StartTrainingRound();
        }

        // Training
        public bool IsTraining => settings.Training;

        public void ResetTraining()
        {
            if (!settings.Training) return;
            StartRound();
            StartTrainingRound();
            // Reset everything for a fresh start of the training round
            for (int i = 0; i < 2; i++) { Array.Clear(state.Fighters[i].InputHistory, 0, state.Fighters[i].InputHistory.Length); state.Fighters[i].HistoryHead = 0; }
        }

        // No intro in training mode
        public void StartTrainingRound()
        {
            SetPhase(MatchPhase.Fighting);
            state.PhaseFrame = SimConstants.FightCueFrames;
            for (int i = 0; i < 2; i++) state.Fighters[i].Meter = SimConstants.MaxMeter;
        }

        void TrainingUpkeep()
        {
            for (int i = 0; i < 2; i++)
            {
                var f = state.Fighters[i];
                f.Meter = SimConstants.MaxMeter;
                if (f.IsKO || f.Health <= 0)
                {
                    f.IsKO = false;
                    if (f.Health < 1) f.Health = 1;
                }
                if (f.ComboCount == 0 && f.HitstunRemaining == 0 && f.BlockstunRemaining == 0) f.Health = state.StartHealth;
            }
        }

        static void InitFighter(Fighter f, int characterId)
        {
            f.CharacterId = characterId;
            Array.Clear(f.InputHistory, 0, f.InputHistory.Length);
            f.HistoryHead = 0;
            f.HitSerial = 0;
            f.LastHitX = 0;
            f.LastHitY = 0;
            f.LastHitBlocked = false;
            f.LastHitStrength = HitStrength.Light;
            f.LastHitDamage = 0;
        }

        void StartRound()
        {
            var s = state;
            SetPhase(MatchPhase.RoundIntro);
            s.RoundTimer = SimConstants.RoundFrames;
            s.Hitstop = 0;
            s.CameraX = SimConstants.StageCenter;
            for (int i = 0; i < 2; i++)
            {
                var p = s.Projectiles[i];
                p.Active = false; p.MoveId = -1; p.X = 0; p.Y = 0; p.VelX = 0; p.VelY = 0; p.Age = 0;
            }
            ResetFighters(s.Fighters[0], SimConstants.StageCenter - SimConstants.StartOffsetX, 1);
            ResetFighters(s.Fighters[1], SimConstants.StageCenter + SimConstants.StartOffsetX, -1);
        }

        // Resets the fighter's state to the starting conditions for a new round
        // Keeps input history intact
        void ResetFighters(Fighter f, int x, int facing)
        {
            f.X = x; f.Y = SimConstants.GroundY; f.VelX = 0; f.VelY = 0; f.Facing = facing;
            f.Health = state.StartHealth;
            f.Action = FighterAction.Idle; f.ActionFrame = 0;
            f.MoveId = -1; f.MoveFrame = 0; f.MoveConnected = false; f.MoveParried = false;
            f.Meter = state.StartMeter; f.ParryLow = false;
            f.Airborne = false; f.AirAttackUsed = false; f.Crouching = false; f.JumpDirection = 0;
            f.LandingRecovery = Characters.Get(f.CharacterId).LandingFrames;
            f.HitstunRemaining = 0; f.BlockstunRemaining = 0; f.IsKO = false;
            f.ComboCount = 0; f.ComboDamage = 0; f.JuggleCount = 0;
            f.PushbackRemaining = 0; f.PushbackTransfers = false; f.PendingThrowDamage = 0; f.GrabFrame = 0; f.ThrowInvulnerable = 0;
            f.BufferedButtons = 0; f.BufferTimer = 0;
        }

        void SetPhase(MatchPhase phase)
        {
            state.Phase = phase;
            state.PhaseFrame = 0;
        }

        void CheckRoundEnd()
        {
            var s = state;
            bool ko1 = s.Fighters[0].Health <= 0;
            bool ko2 = s.Fighters[1].Health <= 0;

            if (ko1 || ko2)
            {
                if (ko1 && ko2) EndRound(Outcome.Draw, RoundEndCause.DoubleKO);
                else EndRound(ko1 ? Outcome.P2 : Outcome.P1, RoundEndCause.KO);
                if (s.Hitstop < SimConstants.KOHitstopFrames) s.Hitstop = SimConstants.KOHitstopFrames;
                return;
            }
            if (s.RoundTimer <= 0)
            {
                int h1 = s.Fighters[0].Health;
                int h2 = s.Fighters[1].Health;
                EndRound(h1 > h2 ? Outcome.P1 : h2 > h1 ? Outcome.P2 : Outcome.Draw, RoundEndCause.Timeout);
            }
        }

        void EndRound(Outcome winner, RoundEndCause cause)
        {
            var s = state;
            s.RoundWinners[s.RoundIndex] = winner;
            s.RoundCause[s.RoundIndex] = cause;
            if (winner == Outcome.P1) s.RoundWins[0]++;
            else if (winner == Outcome.P2) s.RoundWins[1]++;
            SetPhase(MatchPhase.RoundOver);
            s.Projectiles[0].Active = false;
            s.Projectiles[1].Active = false;
        }

        static void RecordInput(Fighter f, ushort input, bool frozen)
        {
            ushort prev = f.InputHistory[f.HistoryHead];
            //During hitstop, only input changes are recorded so motions entered during the freeze are not lost
            if (!frozen || input != prev)
            {
                f.HistoryHead = (f.HistoryHead + 1) % f.InputHistory.Length;
                f.InputHistory[f.HistoryHead] = input;
            }

            ushort pressed = (ushort)(input & ~prev & ButtonMask);
            if (pressed != 0)
            {
                f.BufferedButtons |= pressed;
                f.BufferTimer = SimConstants.ButtonFrameBuffer;
            }
            else if (!frozen && f.BufferTimer > 0)
            {
                f.BufferTimer--;
                if (f.BufferTimer == 0) f.BufferedButtons = 0;
            }
        }

        static CharacterDef Def(Fighter f) => Characters.Get(f.CharacterId);

    }

}