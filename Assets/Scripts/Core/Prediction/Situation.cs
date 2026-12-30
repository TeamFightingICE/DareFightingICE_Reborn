// Situation.cs
// Provides methods to compute the situation code for a fighter, which encodes their current action, distance to the opponent, readiness, and other relevant factors.

using DFIR.Core.Sim;

namespace DFIR.Core.Prediction
{
    public static class Situation
    {
        public const int FacesLeftBit = 0x80;

        public const int OpponentShift = 8, OpponentBits = 2, OpponentMask = (1 << OpponentBits) - 1 << OpponentShift;

        const int Px = SimConstants.SubPixelsPerPixel;


        public static int Of(GameState state, int player)
        {
            var me = state.Fighters[player];
            var opponent = state.Fighters[1 - player];
            int action = state.Phase == MatchPhase.Fighting ? ActionClass(me.Action) : 5;
            int dist = System.Math.Abs(opponent.X - me.X) / Px;
            int d = dist < 100 ? 0 : dist < 200 ? 1 : dist < 320 ? 2 : 3;
            int att = opponent.Action == FighterAction.Attack ? 1 : 0;
            int facing = me.Facing < 0 ? FacesLeftBit : 0;

            if (Scheme < 2) return (action * 4 + d) * 2 + att + facing;

            int opp = HasOpponent(Scheme) && state.Phase == MatchPhase.Fighting ? OpponentClass(opponent) << OpponentShift : 0;
            if (action == 0) return d * 2 + att + facing + opp;
            int ready = action == 5 ? 2 : Ready(me);
            return 8 + (((action - 1) * 3 + ready) * 4 + d) * 2 + att + facing + opp;
        }

        //Which situation code to compute 

        public static int Scheme = 4;

        public static bool HasOpponent(int scheme) => scheme == 3;


        // Determines the class of the opponent based on their current action and state
        // Returns an integer representing the opponent's class:
        // 0 is neutral, 1 is attacking, 2 is in hitstun or being thrown, 3 is in blockstun, 4 is knockdown/wakeup
        public static int OpponentClass(Fighter opponent)
        {
            switch (opponent.Action)
            {
                case FighterAction.Attack:
                    {
                        if (opponent.Y > 0) return 3;
                        var m = Characters.Get(opponent.CharacterId).GetMove(opponent.MoveId);
                        if (m == null) return 0;
                        return opponent.MoveFrame < m.Startup ? 0 : opponent.MoveFrame < m.Startup + m.Active ? 1 : 2;
                    }
                case FighterAction.Prejump:
                case FighterAction.Jump:
                    return 1;
                case FighterAction.Hitstun:
                case FighterAction.Launched:
                case FighterAction.Knockdown:
                case FighterAction.WakeUp:
                case FighterAction.BeingThrown:
                    return 2;
                case FighterAction.Blockstun:
                    return 3;
                default:
                    return 0;
            }
        }

        // Computes the readiness of the fighter based on their current action and frames.
        public static int Ready(Fighter f)
        {
            int left;
            switch (f.Action)
            {
                case FighterAction.Hitstun:
                    left = f.HitstunRemaining;
                    break;
                case FighterAction.Blockstun:
                    left = f.BlockstunRemaining;
                    break;
                case FighterAction.Parry when Scheme >= 4:
                    left = SimConstants.ParryWindowFrames + SimConstants.ParryWhiffRecovery - f.ActionFrame;
                    break;
                case FighterAction.Landing:
                    left = f.LandingRecovery - f.ActionFrame;
                    break;
                case FighterAction.Attack:
                case FighterAction.Parry:
                    {
                        var m = Characters.Get(f.CharacterId).GetMove(f.MoveId);
                        if (m == null) { left = 9; break; }
                        if (m.CancelLevel >= 0 && f.MoveConnected && !f.MoveParried && f.MoveFrame >= m.CancelFrame) { left = 0; break; }
                        left = m.Startup + m.Active + m.Recovery - f.MoveFrame;
                        break;
                    }
                case FighterAction.Knockdown:
                    {
                        var c = Characters.Get(f.CharacterId);
                        left = c.KnockdownFrames - f.ActionFrame + c.WakeUpFrames;
                        break;
                    }
                case FighterAction.WakeUp:
                    left = Characters.Get(f.CharacterId).WakeUpFrames - f.ActionFrame;
                    break;
                case FighterAction.Prejump:
                case FighterAction.Jump:
                    left = f.VelY < 0 && f.Y > 0 ? f.Y / -f.VelY : 9;
                    break;
                default:
                    left = 9;
                    break;
            }
            return left <= 2 ? 0 : left <= 8 ? 1 : 2;
        }

        // 0 is free on ground, 1 is attack/parry 
        // 2 is jump, 3 is hitstun/blockstun/being thrown/launched, 4 is knockdown/wakeup
        // 5 is unknown context
        public static int Context(int code) => code & ~FacesLeftBit;

        public static int OwnContext(int code) => code & (FacesLeftBit - 1);

        public static bool FacesLeft(int code) => (code & FacesLeftBit) != 0;

        public static int Relative(int symbol, int code)
        {
            if (!FacesLeft(code)) return symbol;
            const int l = (int)InputBits.Left, r = (int)InputBits.Right;
            int lr = symbol & (l | r);
            if (lr == l || lr == r) symbol ^= l | r;
            return symbol;
        }

        public static int ActionClass(FighterAction action)
        {
            switch (action)
            {
                case FighterAction.Landing:
                    return Scheme >= 4 ? 1 : 0;
                case FighterAction.Idle:
                case FighterAction.WalkForward:
                case FighterAction.WalkBackward:
                case FighterAction.Crouch:
                    return 0;
                case FighterAction.Attack:
                case FighterAction.Parry:
                    return 1;
                case FighterAction.Prejump:
                case FighterAction.Jump:
                    return 2;
                case FighterAction.Hitstun:
                case FighterAction.Blockstun:
                case FighterAction.BeingThrown:
                case FighterAction.Launched:
                    return 3;
                case FighterAction.Knockdown:
                case FighterAction.WakeUp:
                    return 4;
                default:
                    return 5;
            }
        }

    }
}