// RlAgent.cs
// The frame-by-frame controller of one side for the RL AI (used in the game by RlAi and by Tools/RlTrainer).
//
// Every frame: Tick(state) remembers the opponent (for the delayed observation) and says whether a decision is due.
// A decision is due when the fighter can act (DFI isControl / a cancel window, MctsAi.CanChooseAction) or is in
// blockstun (to pick the guard height), no command is being typed, the last movement hold is over, and more than
// one action is allowed. Then the caller runs the network on Observation / Mask and calls Apply(action); otherwise it
// calls Continue(). Moves are typed with DFI's CommandCenter keys; movement, guards and WAIT are held for HoldFrames.
// Throw tech is a reflex outside the network (DFI's action set has no tech, and the AI sees itself live, so a learned
// tech would be perfect): it techs TechPercent of normal throws, like FundamentalsAi - a human-like rate.

using DFIR.Core.Sim;

namespace DFIR.Core.AI.Rl
{
    public sealed class RlAgent
    {
        public const int DefaultHoldFrames = 4;
        public const int TechPercent = 35;

        public readonly float[] Observation = new float[RlFeatures.Size];
        public readonly bool[] Mask = new bool[RlActions.Count];
        public readonly int Delay, HoldFrames;

        readonly DfiCommandCenter cc = new DfiCommandCenter();
        readonly RlSnapshot[] seen = new RlSnapshot[64];
        int player, facing;
        ushort held;
        int holdLeft;
        uint rng = 1;
        int techThrowId = -1;
        bool techThis, techPressed, wasStunned;
        ushort techKey;

        public RlAgent(int delay = RlFeatures.DefaultDelay, int holdFrames = DefaultHoldFrames)
        {
            Delay = System.Math.Max(0, System.Math.Min(delay, seen.Length - 1));
            HoldFrames = System.Math.Max(1, holdFrames);
        }

        public void Reset(int playerIndex, int seed = 0)
        {
            player = playerIndex;
            rng = (uint)seed * 747796405u + 2891336453u + (uint)playerIndex * 277803737u;
            if (rng == 0) rng = 1;
            techThrowId = -1;
            held = 0;
            holdLeft = 0;
            wasStunned = false;
            techKey = 0;
            techThis = techPressed = false;
            cc.SkillCancel();
            for (int i = 0; i < seen.Length; i++) seen[i].Frame = -1;
        }

        /// <summary>Call once per frame. True = a decision is due: Observation and Mask are filled, call Apply.</summary>
        public bool Tick(GameState s)
        {
            seen[s.Frame % seen.Length] = RlSnapshot.Of(s, 1 - player);
            if (s.Phase != MatchPhase.Fighting)
            {
                cc.SkillCancel();
                holdLeft = 0;
                held = 0;
                return false;
            }
            var me = s.Fighters[player];
            if (me.Action == FighterAction.BeingThrown)
            {
                cc.SkillCancel();
                holdLeft = 0;
                held = 0;
                techKey = TechKey(s, me);
                return false;
            }
            // Entering stun: drop the stale command / hold (e.g. FORWARD_WALK), so blockstun can pick a guard at once.
            // Only on entry: a guard chosen in blockstun is a hold that must last.
            bool stunned = AiState.Stunned(me);
            if (stunned && !wasStunned) { cc.SkillCancel(); holdLeft = 0; held = 0; }
            wasStunned = stunned;
            // Hitstop freezes the game: a decision now would see the same state as the next ones (duplicate samples).
            if (s.Hitstop > 0) return false;
            if (cc.GetSkillFlag() || holdLeft > 0) return false;
            if (RlActions.Mask(me, s.Projectiles[player].Active, Mask) <= 1) return false;

            int frame = s.Frame - Delay;
            var opp = seen[((frame % seen.Length) + seen.Length) % seen.Length];
            if (frame < 0 || opp.Frame != frame) opp = seen[s.Frame % seen.Length];   // round start: nothing older yet
            facing = me.Facing >= 0 ? 1 : -1;
            RlFeatures.Build(s, player, in opp, Observation);
            return true;
        }

        ushort TechKey(GameState s, Fighter me)
        {
            int throwId = s.Frame - me.ActionFrame;
            if (throwId != techThrowId)
            {
                techThrowId = throwId;
                var o = s.Fighters[1 - player];
                bool commandGrab = o.Action == FighterAction.Attack && Characters.Get(o.CharacterId).GetMove(o.MoveId).CommandGrab;
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                techThis = !commandGrab && rng % 100u < TechPercent;
                techPressed = false;
            }
            // Press P+K once, inside the tech window (after a release frame if P or K is still held).
            if (!techThis || techPressed) return 0;
            ushort key = ThrowTech.Key(me);
            if (key != 0) techPressed = true;
            return key;
        }

        /// <summary>The key for this frame when no decision was due.</summary>
        public ushort Continue()
        {
            if (techKey != 0) { ushort k = techKey; techKey = 0; return k; }   // throw tech press
            if (cc.GetSkillFlag()) return cc.GetSkillKey();
            if (holdLeft > 0) { holdLeft--; return held; }
            held = 0;
            return 0;
        }

        /// <summary>Starts the chosen action and returns this frame's key.</summary>
        public ushort Apply(int action)
        {
            if (action == RlActions.Wait) return Hold(0);
            var a = RlActions.All[action];
            if (a.Type == DfiActionType.Movement) return Hold(DfiCommandCenter.Absolute(a.Directions[0], facing));
            held = 0;
            holdLeft = 0;
            cc.CommandCall(a, facing);
            return cc.GetSkillKey();
        }

        ushort Hold(ushort key)
        {
            held = key;
            holdLeft = HoldFrames - 1;
            return key;
        }
    }
}
