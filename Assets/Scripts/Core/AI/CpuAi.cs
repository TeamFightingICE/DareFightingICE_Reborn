// CpuAi.cs
// Built-in rule-based opponent ("CPU") for the DareFightingICE characters. Integer-only and
// seeded, so a CPU-vs-CPU series is reproducible. Behaviour, roughly by priority:
//   - parries attacks it sees coming (low parry against lows), otherwise blocks them
//   - techs some normal throws; against a throw or command grab it sees starting it sometimes back-jumps instead of
//     blocking (blocking loses to grabs), and inside a grappler's command-grab range it sometimes jumps out or jabs
//   - parries or blocks incoming projectiles, anti-airs jump-ins with the rising special
//   - spends meter on the super (projectile supers from range, rushing supers up close)
//   - at long range throws projectiles, at mid range walks in / pokes / jumps in,
//     up close throws, punches and cancels into specials
// It re-decides every few frames (reaction time) and plays multi-frame motions from a queue.

using DFIR.Core.Sim;

namespace DFIR.Core.AI
{
    public sealed class CpuAi : IFighterAI
    {
        const int Px = SimConstants.SubPixelsPerPixel;
        const int QueueSize = 24;
        const ushort Up = (ushort)InputBits.Up, Down = (ushort)InputBits.Down;
        const ushort P = (ushort)InputBits.Punch, K = (ushort)InputBits.Kick;
        const ushort S = (ushort)InputBits.Super, Parry = (ushort)InputBits.Parry;
        const int TechPercent = 30, GrabEscapePercent = 30;

        readonly ushort[] queue = new ushort[QueueSize];
        int queueHead, queueCount;
        int player;
        uint rng;
        ushort held;          // input repeated until the next decision
        int holdFrames;
        int techThrowId = -1;  // the throw the tech decision below was made for
        bool techThis;

        public string Name => "CPU";

        public void Reset(int playerIndex, int seed)
        {
            lastFrame = -1;
            player = playerIndex;
            rng = (uint)seed * 2654435761u + 0x9E3779B9u + (uint)playerIndex * 7919u;
            if (rng == 0) rng = 1;
            queueHead = queueCount = 0;
            held = 0;
            holdFrames = 0;
            techThrowId = -1;
        }

        uint Next()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return rng;
        }

        int Percent() => (int)(Next() % 100u);

        void Push(ushort input)
        {
            if (queueCount == QueueSize) return;
            queue[(queueHead + queueCount) % QueueSize] = input;
            queueCount++;
        }

        ushort Pop()
        {
            if (queueCount == 0) return 0;
            ushort q = queue[queueHead];
            queueHead = (queueHead + 1) % QueueSize;
            queueCount--;
            return q;
        }

        int lastFrame = -1;
        ushort lastOutput;

        public ushort Decide(GameState s)
        {
            if (s.Frame == lastFrame) return lastOutput;   // asked twice for one frame (GGPO stall): don't advance queues / rng
            lastFrame = s.Frame;
            return lastOutput = DecideFrame(s);
        }

        ushort DecideFrame(GameState s)
        {
            if (s.Phase != MatchPhase.Fighting)
            {
                queueCount = 0;
                holdFrames = 0;
                return 0;
            }
            var me = s.Fighters[player];
            var them = s.Fighters[1 - player];
            var myDef = Characters.Get(me.CharacterId);
            var theirDef = Characters.Get(them.CharacterId);

            // ---- Being thrown: tech a normal throw some of the time (decided once per throw).
            if (me.Action == FighterAction.BeingThrown)
            {
                queueCount = 0;
                holdFrames = 0;
                int throwId = s.Frame - me.ActionFrame;
                if (techThrowId != throwId)
                {
                    techThrowId = throwId;
                    var grab = them.Action == FighterAction.Attack ? theirDef.GetMove(them.MoveId) : null;
                    techThis = grab != null && !grab.CommandGrab && Percent() < TechPercent;
                }
                return techThis ? ThrowTech.Key(me) : (ushort)0;
            }
            if (AiState.Stunned(me)) { queueCount = 0; holdFrames = 0; }   // the cut-off motion / hold is stale
            if (queueCount > 0) return Pop();
            ushort fwd = (ushort)(me.Facing > 0 ? InputBits.Right : InputBits.Left);
            ushort back = (ushort)(me.Facing > 0 ? InputBits.Left : InputBits.Right);
            int dist = System.Math.Abs(them.X - me.X) / Px;
            bool free = CanAct(me);

            // ---- Defence: an attack is about to come out nearby.
            if (them.Action == FighterAction.Attack && dist < 260 && !me.Airborne)
            {
                var tm = theirDef.GetMove(them.MoveId);
                int framesToHit = tm.Startup + 1 - them.MoveFrame;
                if (tm.Type == MoveType.Throw)
                {
                    // Blocking loses to a grab: sometimes jump away from it instead.
                    if (free && Percent() < GrabEscapePercent) { Hold((ushort)(Up | back), 3); return held; }
                    return 0;
                }
                if (free && framesToHit >= 1 && framesToHit <= 5 && tm.Type != MoveType.Throw && Percent() < 25)
                    return (ushort)(Parry | (tm.Guard == GuardType.Low ? Down : 0));
                if (tm.Guard == GuardType.Overhead || them.Airborne) return back;
                return (ushort)(back | Down);
            }

            var shot = s.Projectiles[1 - player];
            if (shot.Active && (shot.VelX > 0) == (shot.X < me.X) && System.Math.Abs(shot.X - me.X) / Px < 240 && !me.Airborne)
            {
                int speed = System.Math.Abs(shot.VelX) / Px;
                int framesToHit = speed > 0 ? (System.Math.Abs(shot.X - me.X) / Px - 40) / speed : 99;
                var guard = AiShots.Guard(s, 1 - player);
                if (free && framesToHit >= 0 && framesToHit <= 4 && Percent() < 35) return (ushort)(Parry | (guard == GuardType.Low ? Down : 0));
                return guard == GuardType.Overhead ? back : (ushort)(back | Down);
            }

            if (me.BlockstunRemaining > 0 || me.HitstunRemaining > 0) return (ushort)(back | Down);

            // ---- Anti-air.
            if (them.Airborne && dist < 160 && them.VelY < 0 && free && Percent() < 30)
            {
                queueCount = 0;
                Push(fwd); Push(Down); Push((ushort)(Down | fwd | K)); Push(0);
                return Pop();
            }

            if (holdFrames > 0)
            {
                holdFrames--;
                return held;
            }
            if (!free) return 0;

            // ---- A grappler in command-grab range: don't just stand there.
            int grabGap = CommandGrabRange(them.CharacterId);
            if (grabGap > 0 && System.Math.Abs(them.X - me.X) - myDef.PushStand.X1 - theirDef.PushStand.X1 <= grabGap + 10 * Px)
            {
                int r = Percent();
                if (r < 12) { Hold((ushort)(Up | back), 3); return held; }
                if (r < 20) { Push(P); Push(0); return Pop(); }
            }

            // ---- Super.
            var super = myDef.GetMove(DFIMoves.Super);
            bool projectileSuper = super.Projectile != null;
            if (me.Meter >= super.MeterCost && (projectileSuper ? dist > 150 : dist < 260) && Percent() < 35)
            {
                Push(Down); Push(Down); Push((ushort)(Down | fwd)); Push(fwd); Push((ushort)(fwd | S)); Push(0);
                return Pop();
            }

            int roll = Percent();
            bool hasFireball = myDef.GetMove(DFIMoves.QcfA).Projectile != null;
            if (dist > 300)
            {
                if (hasFireball && !s.Projectiles[player].Active && roll < 40) Motion(Down, (ushort)(Down | fwd), fwd, roll < 15 ? K : P);
                else if (roll < 55) { Push((ushort)(Up | fwd)); Push((ushort)(Up | fwd)); Wait(14); Push(K); Push(0); }
                else Hold(fwd, 10 + (int)(Next() % 14u));
            }
            else if (dist > 120)
            {
                if (roll < 35) Hold(fwd, 6 + (int)(Next() % 10u));
                else if (roll < 50) { Push(fwd); Push((ushort)(fwd | K)); Push(0); }                 // forward kick poke
                else if (roll < 62) Motion(Down, (ushort)(Down | back), back, K);                     // back special (rush)
                else if (roll < 74) { Push((ushort)(Up | fwd)); Push((ushort)(Up | fwd)); Wait(16); Push(K); Push(0); }
                else if (hasFireball && !s.Projectiles[player].Active && roll < 84) Motion(Down, (ushort)(Down | fwd), fwd, P);
                else Hold((ushort)(back | Down), 8 + (int)(Next() % 12u));
            }
            else
            {
                if (roll < 25 && dist > 90) Hold(fwd, 4);                                             // step into throw range
                else if (roll < 25) { Push((ushort)(back | P)); Push(0); }                             // throw
                else if (roll < 45) { Push(P); Push(0); Push(0); Push(Down); Push((ushort)(Down | fwd)); Push((ushort)(fwd | P)); Push(0); }
                else if (roll < 60) { Push((ushort)(Down | K)); Push(Down); Push(0); }
                else if (roll < 72) { Push(K); Push(0); }
                else if (roll < 82) Motion(fwd, Down, (ushort)(Down | fwd), P);                       // rising special
                else Hold((ushort)(back | Down), 8 + (int)(Next() % 10u));
            }
            return queueCount > 0 ? Pop() : held;
        }

        static readonly int[] grabRangeCache = new int[Characters.Count];   // one per character (a fixed 16 dropped later ones)

        /// <summary>Longest command-grab range (body gap, sub-pixels) of a character, ignoring supers; 0 if none.</summary>
        static int CommandGrabRange(int characterId)
        {
            if (characterId < 0 || characterId >= grabRangeCache.Length) return 0;
            int cached = grabRangeCache[characterId];
            if (cached != 0) return cached > 0 ? cached : 0;
            int best = 0;
            foreach (var m in Characters.Get(characterId).Moves)
                if (m != null && m.Type == MoveType.Throw && m.CommandGrab && m.MeterCost == 0 && m.ThrowRange > best) best = m.ThrowRange;
            grabRangeCache[characterId] = best > 0 ? best : -1;
            return best;
        }

        static bool CanAct(Fighter me)
        {
            switch (me.Action)
            {
                case FighterAction.Idle:
                case FighterAction.WalkForward:
                case FighterAction.WalkBackward:
                case FighterAction.Crouch:
                    return true;
                default:
                    return false;
            }
        }

        void Hold(ushort input, int frames)
        {
            held = input;
            holdFrames = frames;
        }

        void Wait(int frames)
        {
            for (int i = 0; i < frames; i++) Push(0);
        }

        /// <summary>Three-direction motion, button on the last direction, then release.</summary>
        void Motion(ushort first, ushort second, ushort last, ushort button)
        {
            Push(first);
            Push(first);
            Push(second);
            Push(last);
            Push((ushort)(last | button));
            Push(0);
            held = 0;
        }
    }
}
