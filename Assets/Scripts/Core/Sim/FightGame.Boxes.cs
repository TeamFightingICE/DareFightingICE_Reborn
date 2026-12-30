// FightGame.Boxes.cs
// World space boxes for a fighter


using System.Collections.Generic;

namespace DFIR.Core.Sim
{
    public sealed partial class FightGame
    {

        public static void CollectBoxes(GameState state, int index, List<SimBox> results)
        {
            var f = state.Fighters[index];
            var o = state.Fighters[1 - index];
            var c = Characters.Get(f.CharacterId);

            MoveDef m = f.Action == FighterAction.Attack ? c.GetMove(f.MoveId) : null;

            Box push = f.Airborne ? c.PushAir : f.Crouching ? c.PushCrouch : c.PushStand;
            if (m != null && !m.BodyBox.IsEmpty) push = m.BodyBox;
            results.Add(new SimBox(BoxType.Push, index, push.ToWorld(f.X, f.Y, f.Facing)));

            bool invulnerable = f.Action == FighterAction.Knockdown || f.Action == FighterAction.WakeUp ||
                            f.Action == FighterAction.KO || f.Action == FighterAction.BeingThrown ||
                            o.Action == FighterAction.BeingThrown || (m != null && m.IsInvulnerable(f.MoveFrame));

            if (!invulnerable)
            {
                results.Add(new SimBox(BoxType.Hurt, index, BodyHurtbox(f, c).ToWorld(f.X, f.Y, f.Facing)));
                Box extra = ExtraHurtbox(f, c);
                if (!extra.IsEmpty) results.Add(new SimBox(BoxType.Hurt, index, extra.ToWorld(f.X, f.Y, f.Facing)));
            }

            if (m != null && !f.MoveConnected && m.IsActive(f.MoveFrame) && m.Type == MoveType.Throw && m.ThrowRange > 0)
            {
                var ps = c.PushStand;
                results.Add(new SimBox(BoxType.Throw, index, new Box(ps.X1, ps.Y0, ps.X1 + m.ThrowRange, ps.Y1).ToWorld(f.X, f.Y, f.Facing)));
            }
            else if (m != null && !f.MoveConnected && m.IsActive(f.MoveFrame) && !m.Hitbox.IsEmpty)
            {
                var type = m.Type == MoveType.Throw ? BoxType.Throw : BoxType.Hit;
                results.Add(new SimBox(type, index, m.Hitbox.ToWorld(f.X, f.Y, f.Facing)));
            }

            var p = state.Projectiles[index];
            if (p.Active)
            {
                var pd = c.GetMove(p.MoveId).Projectile;
                results.Add(new SimBox(BoxType.Projectile, index, pd.Hitbox.ToWorld(p.X, p.Y, p.Facing)));
            }
        }

    }
}