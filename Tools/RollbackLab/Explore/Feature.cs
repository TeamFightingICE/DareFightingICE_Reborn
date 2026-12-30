// Features.cs

using System;
using DFIR.Core.Prediction;
using DFIR.Core.Sim;

namespace DFIR.RollbackLab
{
    static class Feat
    {
        const int Px = SimConstants.SubPixelsPerPixel;

        public const int FineDistShift = 0, FineDistBits = 5;
        public const int OppAirShift = 5;
        public const int ProjShift = 7;
        public const int OppAttackShift = 9;
        public const int MeterBit = 1 << 11;
        public const int CornerBit = 1 << 12;
        public const int OppClassShift = 13;
        public const int CanActBit = 1 << 15;

        public static uint Of(GameState s, int player)
        {
            if (s.Phase != MatchPhase.Fighting) return 0;
            var me = s.Fighters[player];
            var them = s.Fighters[1 - player];
            uint code = 0;
            int dist = Math.Abs(them.X - me.X) / Px;
            code |= (uint)Math.Min(31, dist / 16) << FineDistShift;
            if (them.Airborne || them.Y > 0) code |= (uint)(them.VelY < 0 ? 2 : 1) << OppAirShift;
            var shot = s.Projectiles[1 - player];
            if (shot.Active && (shot.VelX > 0) == (shot.X < me.X))
            {
                int d = Math.Abs(shot.X - me.X) / Px;
                code |= (uint)(d < 100 ? 1 : d < 200 ? 2 : 3) << ProjShift;
            }
            if (them.Action == FighterAction.Attack)
            {
                var m = Characters.Get(them.CharacterId).GetMove(them.MoveId);
                int toHit = m == null ? 99 : m.Startup + 1 - them.MoveFrame;
                code |= (uint)(toHit < 1 ? 3 : toHit <= 5 ? 1 : 2) << OppAttackShift;
            }
            var super = Characters.Get(me.CharacterId).GetMove(DFIMoves.Super);
            if (super != null && super.MeterCost > 0 && me.Meter >= super.MeterCost) code |= MeterBit;
            int behind = me.Facing > 0 ? me.X : SimConstants.StageWidth - me.X;
            if (behind < SimConstants.EdgeMargin + 80 * Px) code |= CornerBit;
            code |= (uint)Situation.OpponentClass(them) << OppClassShift;
            switch (me.Action)
            {
                case FighterAction.Idle:
                case FighterAction.WalkForward:
                case FighterAction.WalkBackward:
                case FighterAction.Crouch:
                    code |= CanActBit;
                    break;
            }
            return code;
        }
    }
}
