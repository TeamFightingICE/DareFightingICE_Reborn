// RlFeatures.cs
// What the RL AI sees and what it can do.
//
// RlActions: DareFightingICE's action names (DfiActions: the super, the ground set, the air set, in that order) plus
// WAIT (neutral). Mask() allows exactly what DFI's ableAction allows (MctsAi.Able: meter, ground / air, one projectile
// at a time, cancels), only STAND_GUARD / CROUCH_GUARD while in blockstun, and always WAIT.
//
// RlFeatures: a fixed-size float vector, everything relative to the AI (x mirrored by its facing):
//   per fighter (itself live, the OPPONENT as seen RlNetwork.ObservationDelay frames ago - human-like reaction):
//     dx, y, vx, vy, health, meter, action (one-hot), move (one-hot), move frame / frames left / frames to active /
//     active / connected, hitstun, blockstun, airborne, crouching, air attack used, and its projectile (on, dx, dy, vx);
//   globals: round timer, round wins, both characters (one-hot), position on the stage.
// RlSnapshot stores what is needed of a fighter on one frame (the AI keeps a ring of the opponent's).

using System;
using DFIR.Core.Sim;

namespace DFIR.Core.AI.Rl
{
    public static class RlActions
    {
        public static readonly DfiAction[] All = Build();
        /// <summary>Index of WAIT (no input for the hold time).</summary>
        public static readonly int Wait = All.Length;
        public static int Count => All.Length + 1;
        static readonly int standGuard = Array.FindIndex(All, a => a.Name == "STAND_GUARD");
        static readonly int crouchGuard = Array.FindIndex(All, a => a.Name == "CROUCH_GUARD");

        static DfiAction[] Build()
        {
            var list = new System.Collections.Generic.List<DfiAction> { DfiActions.Super };
            list.AddRange(DfiActions.Ground);
            list.AddRange(DfiActions.Air);
            return list.ToArray();
        }

        public static string NameOf(int action) => action == Wait ? "WAIT" : All[action].Name;

        /// <summary>Fills mask; returns the number of allowed actions.</summary>
        public static int Mask(Fighter f, bool projectileOnScreen, bool[] mask)
        {
            Array.Clear(mask, 0, mask.Length);
            mask[Wait] = true;
            int n = 1;
            if (f.Action == FighterAction.Blockstun)
            {
                mask[standGuard] = mask[crouchGuard] = true;
                return 3;
            }
            if (!MctsAi.CanChooseAction(f)) return n;
            for (int i = 0; i < All.Length; i++)
                if (MctsAi.Able(f, All[i], projectileOnScreen)) { mask[i] = true; n++; }
            return n;
        }
    }

    /// <summary>A fighter (and its projectile) on one frame.</summary>
    public struct RlSnapshot
    {
        public int Frame;
        public int CharacterId, X, Y, VelX, VelY, Health, Meter, MoveId, MoveFrame, Hitstun, Blockstun;
        public FighterAction Action;
        public bool MoveConnected, Airborne, Crouching, AirAttackUsed;
        public bool ShotActive;
        public int ShotX, ShotY, ShotVelX;

        public static RlSnapshot Of(GameState s, int index)
        {
            var f = s.Fighters[index];
            var p = s.Projectiles[index];
            return new RlSnapshot
            {
                Frame = s.Frame, CharacterId = f.CharacterId, X = f.X, Y = f.Y, VelX = f.VelX, VelY = f.VelY,
                Health = f.Health, Meter = f.Meter, MoveId = f.MoveId, MoveFrame = f.MoveFrame,
                Hitstun = f.HitstunRemaining, Blockstun = f.BlockstunRemaining, Action = f.Action,
                MoveConnected = f.MoveConnected, Airborne = f.Airborne, Crouching = f.Crouching, AirAttackUsed = f.AirAttackUsed,
                ShotActive = p.Active, ShotX = p.X, ShotY = p.Y, ShotVelX = p.VelX,
            };
        }
    }

    public static class RlFeatures
    {
        public const int DefaultDelay = 15;
        const int Px = SimConstants.SubPixelsPerPixel;
        const int ActionKinds = (int)FighterAction.Parry + 1;
        const int PerFighter = 6 + ActionKinds + DFIMoves.Count + 5 + 5 + 4;
        /// <summary>One-hot character slots, fixed by the network's input size (a fifth character needs a retrain).</summary>
        public const int CharacterSlots = 4;
        const int Globals = 3 + 2 * CharacterSlots + 2;
        public const int Size = 2 * PerFighter + Globals;

        /// <summary>Writes the observation of `player` (live) against the opponent snapshot `opp` into x.</summary>
        public static void Build(GameState s, int player, in RlSnapshot opp, float[] x)
        {
            var me = RlSnapshot.Of(s, player);
            int facing = s.Fighters[player].Facing >= 0 ? 1 : -1;
            int o = 0;
            Fighter(in me, in me, facing, x, ref o);
            Fighter(in opp, in me, facing, x, ref o);
            x[o++] = s.RoundTimer / (float)SimConstants.RoundFrames;
            x[o++] = s.RoundWins[player] * 0.5f;
            x[o++] = s.RoundWins[1 - player] * 0.5f;
            for (int c = 0; c < CharacterSlots; c++) x[o++] = me.CharacterId == c ? 1f : 0f;
            for (int c = 0; c < CharacterSlots; c++) x[o++] = opp.CharacterId == c ? 1f : 0f;
            float stage = (me.X - SimConstants.StageCenter) * facing / (float)(SimConstants.StageWidth / 2);
            x[o++] = stage;
            x[o++] = Math.Abs(stage);
        }

        static void Fighter(in RlSnapshot f, in RlSnapshot me, int facing, float[] x, ref int o)
        {
            x[o++] = (f.X - me.X) * facing / (400f * Px);
            x[o++] = f.Y / (200f * Px);
            x[o++] = f.VelX * facing / (10f * Px);
            x[o++] = f.VelY / (20f * Px);
            x[o++] = f.Health / (float)SimConstants.MaxHealth;
            x[o++] = f.Meter / (float)SimConstants.MaxMeter;
            for (int a = 0; a < ActionKinds; a++) x[o++] = (int)f.Action == a ? 1f : 0f;
            bool attacking = f.Action == FighterAction.Attack;
            for (int m = 0; m < DFIMoves.Count; m++) x[o++] = attacking && f.MoveId == m ? 1f : 0f;
            if (attacking)
            {
                var md = Characters.Get(f.CharacterId).GetMove(f.MoveId);
                x[o++] = Clip(f.MoveFrame / 30f, 3);
                x[o++] = Clip((md.Total - f.MoveFrame) / 30f, 3);
                x[o++] = Clip((md.FirstActiveFrame - f.MoveFrame) / 20f, 1);
                x[o++] = md.IsActive(f.MoveFrame) ? 1f : 0f;
                x[o++] = f.MoveConnected ? 1f : 0f;
            }
            else { for (int i = 0; i < 5; i++) x[o++] = 0f; }
            x[o++] = Clip(f.Hitstun / 30f, 3);
            x[o++] = Clip(f.Blockstun / 30f, 3);
            x[o++] = f.Airborne ? 1f : 0f;
            x[o++] = f.Crouching ? 1f : 0f;
            x[o++] = f.AirAttackUsed ? 1f : 0f;
            x[o++] = f.ShotActive ? 1f : 0f;
            x[o++] = f.ShotActive ? (f.ShotX - me.X) * facing / (400f * Px) : 0f;
            x[o++] = f.ShotActive ? f.ShotY / (200f * Px) : 0f;
            x[o++] = f.ShotActive ? f.ShotVelX * facing / (10f * Px) : 0f;
        }

        static float Clip(float v, float limit) => v > limit ? limit : v < -limit ? -limit : v;
    }
}
