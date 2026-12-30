// IFighterAI.cs
// Defines the interface for AI-controlled fighters in the game

using DFIR.Core.Sim;

namespace DFIR.Core.AI
{
    public interface IFighterAI
    {
        string Name { get; }    

        void Reset(int playerIndex, int seed);

        ushort Decide(GameState state);
    }

    public static class AiShots
    {
        public static GuardType Guard(GameState state, int owner)
        {
            var p = state.Projectiles[owner];
            var def = p.Active ? Characters.Get(state.Fighters[owner].CharacterId).GetMove(p.MoveId)?.Projectile : null;
            return def != null ? def.Guard : GuardType.Mid;
        }
    }

    public static class AiState
    {
        public static bool Stunned(Fighter f) => 
            f.Action == FighterAction.Hitstun || f.Action == FighterAction.Blockstun || f.Action == FighterAction.Launched || f.Action == FighterAction.Knockdown;
    
    }

    public static class ThrowTech
    {
        const ushort PK = (ushort)(InputBits.Punch | InputBits.Kick);

        public static ushort Key(Fighter me)
        {
            if (me.ActionFrame >= SimConstants.ThrowTechFrames) return 0;
            return (me.CurrentInput & PK) != 0 ? (ushort)0 : PK;
        }
    }
}