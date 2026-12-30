// FundamentalsAi.cs
// "FUNDAMENTALS": a character-agnostic, scripted Street Fighter player for balance testing. Everything it knows about
// a character comes from the move data (startup, reach, frame advantage on block, invincibility, guard type), read
// once per character into a MoveBook, so it plays every character - and every re-tuned version - the same way.
//
// Perception like a human: its own fighter is seen live, the opponent (fighter and projectile) ReactionFrames (15)
// frames late. So it blocks slow overheads but not fast ones, can't react to a 10f low, and punishes from what it saw.
//
// Behaviour, by priority:
//   * throws: techs a normal throw TechPercent of the time (command grabs can't be teched);
//   * hit confirm: when its cancellable move HIT (it sees hit / block at impact, like the hit spark), cancels into its
//     most damaging special or super that reaches; when blocked, only into a projectile or a special that is safe;
//   * defence: crouch-blocks by default (down-back), stands against jump-ins and overheads it has seen;
//   * punishes what it saw: a whiffed or unsafe move still recovering -> the most damaging move that hits in time;
//   * anti-airs a jump it has seen (extrapolated 15 frames) with its best anti-air;
//   * respects a grappler: within the opponent's command-grab range it sometimes back-jumps or jabs instead of blocking;
//   * neutral by body gap: fireballs at range, walks in, footsies at poke range (pokes, walks back to bait), and up
//     close throws / lows / overheads / command grabs; jump-ins with an air attack timed on the way down.
// Integer-only and seeded: the same seed gives the same match.

using System;
using System.Collections.Generic;
using DFIR.Core.Sim;

namespace DFIR.Core.AI
{
    public sealed class FundamentalsAi : IFighterAI
    {
        const int Px = SimConstants.SubPixelsPerPixel;
        public const int ReactionFrames = 15;
        const int TechPercent = 35, PunishPercent = 80, AntiAirPercent = 65, ConfirmPercent = 85;

        readonly DfiCommandCenter cc = new DfiCommandCenter();
        readonly OppView[] seen = new OppView[32];
        int player;
        uint rng;
        int lastFrame = -1;
        ushort lastOutput;
        ushort held;
        int holdFrames;
        int techDecidedSerial = -1;
        bool techThisThrow;

        public string Name => "FUNDAMENTALS";

        public void Reset(int playerIndex, int seed)
        {
            player = playerIndex;
            rng = (uint)seed * 2246822519u + 0x2545F491u + (uint)playerIndex * 104729u;
            if (rng == 0) rng = 1;
            lastFrame = -1;
            lastOutput = 0;
            held = 0;
            holdFrames = 0;
            techDecidedSerial = -1;
            cc.SkillCancel();
            for (int i = 0; i < seen.Length; i++) seen[i].Frame = -1;
        }

        uint Next()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return rng;
        }

        int Percent() => (int)(Next() % 100u);
        int Range(int lo, int hi) => lo + (int)(Next() % (uint)(hi - lo + 1));

        // ------------------------------------------------------------------ perception

        /// <summary>What it remembers of the opponent on one frame.</summary>
        struct OppView
        {
            public int Frame;
            public int X, Y, VelX, VelY;
            public FighterAction Action;
            public int MoveId, MoveFrame;
            public bool Airborne, MoveConnected;
            public bool ShotActive;
            public int ShotX, ShotVelX;
            public GuardType ShotGuard;
        }

        void Remember(GameState s)
        {
            var o = s.Fighters[1 - player];
            var p = s.Projectiles[1 - player];
            ref var v = ref seen[s.Frame % seen.Length];
            v.Frame = s.Frame;
            v.X = o.X; v.Y = o.Y; v.VelX = o.VelX; v.VelY = o.VelY;
            v.Action = o.Action; v.MoveId = o.MoveId; v.MoveFrame = o.MoveFrame;
            v.Airborne = o.Airborne; v.MoveConnected = o.MoveConnected;
            v.ShotActive = p.Active; v.ShotX = p.X; v.ShotVelX = p.VelX; v.ShotGuard = AiShots.Guard(s, 1 - player);
        }

        bool Perceived(int frame, out OppView v)
        {
            v = seen[((frame % seen.Length) + seen.Length) % seen.Length];
            return frame >= 0 && v.Frame == frame;
        }

        // ------------------------------------------------------------------ decision

        public ushort Decide(GameState s)
        {
            if (s.Frame == lastFrame) return lastOutput;
            lastFrame = s.Frame;
            Remember(s);
            if (s.Phase != MatchPhase.Fighting)
            {
                cc.SkillCancel();
                holdFrames = 0;
                return lastOutput = 0;
            }
            return lastOutput = Think(s);
        }

        ushort Think(GameState s)
        {
            var me = s.Fighters[player];
            var opp = s.Fighters[1 - player];
            var book = MoveBook.Of(me.CharacterId);
            var theirs = MoveBook.Of(opp.CharacterId);
            int facing = me.Facing >= 0 ? 1 : -1;
            ushort back = DfiCommandCenter.Absolute(4, facing);
            ushort downBack = DfiCommandCenter.Absolute(1, facing);

            // Throw tech (decided once per throw).
            if (me.Action == FighterAction.BeingThrown)
            {
                cc.SkillCancel();
                int throwId = s.Frame - me.ActionFrame;
                if (techDecidedSerial != throwId)
                {
                    techDecidedSerial = throwId;
                    var tm = opp.Action == FighterAction.Attack ? Characters.Get(opp.CharacterId).GetMove(opp.MoveId) : null;
                    techThisThrow = tm != null && !tm.CommandGrab && Percent() < TechPercent;
                }
                return techThisThrow ? ThrowTech.Key(me) : (ushort)0;
            }

            if (AiState.Stunned(me)) { cc.SkillCancel(); holdFrames = 0; }   // stale command / hold (it only guards in stun)
            if (cc.GetSkillFlag()) return cc.GetSkillKey();

            bool sawOpp = Perceived(s.Frame - ReactionFrames, out var o);
            if (!sawOpp) return downBack;
            int dist = Math.Abs(Predict(o, theirs.Def.Gravity).X - me.X);
            int gap = dist - book.Front - theirs.Front;   // body gap, sub-pixels
            bool projectileOut = s.Projectiles[player].Active;

            // Hit confirm / cancels while my move is running.
            if (me.Action == FighterAction.Attack)
            {
                // Not during hitstop: the move is frozen, so the cancel would be decided (and typed) again every frozen
                // frame. The window is still open when hitstop ends (it counts move frames).
                if (s.Hitstop == 0 && CanCancel(me, book, out var current))
                {
                    bool hit = opp.Action == FighterAction.Hitstun || opp.Action == FighterAction.Launched;
                    bool blocked = opp.Action == FighterAction.Blockstun;
                    if (hit && Percent() < ConfirmPercent)
                    {
                        var c = book.BestCancel(current, me.Meter, gap, projectileOut, mustBeSafe: false);
                        if (c != null) return Perform(c, facing);
                    }
                    else if (blocked && Percent() < 30)
                    {
                        var c = book.BestCancel(current, me.Meter, gap, projectileOut, mustBeSafe: true);
                        if (c != null) return Perform(c, facing);
                    }
                }
                return GuardFor(me, o, theirs, facing);
            }

            if (me.Airborne) return AirPlay(me, o, book, gap, facing);
            if (!GroundFree(me)) return GuardFor(me, o, theirs, facing);

            // ---- Reactions to what it saw ReactionFrames ago.
            if (o.Action == FighterAction.Attack && !o.Airborne)
            {
                var tm = theirs.Def.GetMove(o.MoveId);
                int nowFrame = o.MoveFrame + ReactionFrames;          // where that move is now (if it wasn't cancelled)
                int remaining = tm.Total - nowFrame;
                bool recovering = tm.Projectile == null ? nowFrame > tm.LastActiveFrame : nowFrame > tm.SpawnFrame;
                if (recovering && remaining > 0 && Percent() < PunishPercent)
                {
                    var p = book.BestPunish(remaining, gap, me.Meter, projectileOut || o.ShotActive);   // a shot would clash with theirs
                    if (p != null) { holdFrames = 0; return Perform(p, facing); }
                }
                if (!recovering && tm.Type != MoveType.Throw && theirs.Reaches(tm, Math.Max(0, gap - 30 * Px)))   // guard 30 px beyond its reach
                    return GuardFor(me, o, theirs, facing);
            }

            if (o.Airborne && o.Action != FighterAction.Launched)
            {
                var at = Predict(o, theirs.Def.Gravity);
                int aGap = Math.Abs(at.X - me.X) - book.Front - theirs.Front;
                bool comingIn = Math.Sign(me.X - o.X) == Math.Sign(o.VelX) || Math.Abs(o.VelX) < 2 * Px;
                if (comingIn && at.VelY < 0 && aGap < 110 * Px && at.Y < 220 * Px)
                {
                    if (book.AntiAir != null && Percent() < AntiAirPercent) { holdFrames = 0; return Perform(book.AntiAir, facing); }
                    return back;
                }
                if (aGap < 200 * Px) return back;   // stand-block the jump-in
            }

            if (o.ShotActive && Math.Sign(o.ShotVelX) == Math.Sign(me.X - o.ShotX))
            {
                // signed: a shot that will be past us by the time we react is no reason to crouch
                int ahead = Math.Sign(o.ShotVelX) * (me.X - (o.ShotX + o.ShotVelX * ReactionFrames));
                int speed = Math.Max(Px, Math.Abs(o.ShotVelX));
                int arrive = Math.Max(0, ahead - book.Front) / speed;
                if (ahead >= 0 && arrive < 30)
                {
                    // Jump it from the right distance, else block it.
                    if (arrive > 8 && arrive < 16 && gap > 160 * Px && gap < 320 * Px && Percent() < 25)
                        return Perform(DfiMovement.ForJump, facing);
                    return o.ShotGuard == GuardType.Overhead ? back : downBack;
                }
            }

            // A grappler in command-grab range: don't just sit there blocking.
            if (theirs.CommandGrab != null && gap <= theirs.CommandGrab.ThrowRange + 10 * Px && GroundFreeView(o) && holdFrames <= 0)
            {
                int r = Percent();
                if (r < 22) return Perform(DfiMovement.BackJump, facing);
                if (r < 36 && book.Jab != null) return Perform(book.Jab, facing);
            }

            if (holdFrames > 0)
            {
                holdFrames--;
                return held;
            }
            return Neutral(me, book, gap, facing, projectileOut);
        }

        ushort Neutral(Fighter me, MoveBook book, int gap, int facing, bool projectileOut)
        {
            ushort fwd = DfiCommandCenter.Absolute(6, facing), back = DfiCommandCenter.Absolute(4, facing);
            ushort downBack = DfiCommandCenter.Absolute(1, facing);
            int roll = Percent();

            if (gap <= book.ThrowRange)
            {
                // Up close: throws, lows, overheads, the command grab - and sometimes just block.
                if (book.CommandGrab != null && gap <= book.CommandGrab.ThrowRange && roll < 30) return Perform(book.CommandGrabAction, facing);
                if (roll < 50) return Perform(Percent() < 60 ? book.ThrowB : book.ThrowA, facing);
                if (roll < 72 && book.FastLow != null) return Perform(book.FastLow, facing);
                if (roll < 80 && book.Overhead != null) return Perform(book.Overhead, facing);
                if (roll < 92) return Hold(downBack, Range(6, 12));
                return Hold(back, Range(5, 10));
            }

            var poke = book.BestPoke(gap);
            if (poke != null && gap <= book.PokeRange)
            {
                // Footsies.
                if (roll < 35) return Perform(poke, facing);
                if (roll < 43 && book.Sweep != null && book.Reaches(book.Sweep.Def, gap)) return Perform(book.Sweep.Action, facing);
                var special = book.SpecialPoke(gap);
                if (roll >= 43 && roll < 52 && special != null) return Perform(special, facing);
                if (roll < 63) return Hold(back, Range(8, 14));
                if (roll < 80) return Hold(fwd, Range(4, 8));
                if (roll < 88 && book.Fireball != null && !projectileOut) return Perform(book.Fireball, facing);
                return Hold(downBack, Range(6, 12));
            }

            // Out of range.
            if (book.Fireball != null && !projectileOut && gap > 200 * Px && roll < 35) return Perform(book.Fireball, facing);
            if (roll < 47 && gap < 330 * Px && gap > 120 * Px) return Perform(DfiMovement.ForJump, facing);   // ~12% jump-ins
            if (roll < 60) return Hold(downBack, Range(6, 14));
            return Hold(fwd, Range(8, 18));
        }

        ushort AirPlay(Fighter me, OppView o, MoveBook book, int gap, int facing)
        {
            if (me.Action != FighterAction.Jump || me.AirAttackUsed || book.JumpIn == null) return 0;
            if (me.VelY < 0 && me.Y < 170 * Px && gap < book.JumpInReach && me.Y > 30 * Px) return Perform(book.JumpIn, facing);
            return 0;
        }

        /// <summary>
        /// Guard input against what it saw: crouch by default, stand against jump-ins and overheads, including an
        /// overhead projectile still coming in after its thrower recovered (LUD's Hammer Fist).
        /// </summary>
        static ushort GuardFor(Fighter me, OppView o, MoveBook theirs, int facing)
        {
            bool overheadShot = o.ShotActive && o.ShotGuard == GuardType.Overhead && o.Action != FighterAction.Attack &&
                                Math.Sign(o.ShotVelX) == Math.Sign(me.X - o.ShotX);
            bool stand = StandBlock(theirs.Def.Id, o.Action, o.MoveId, o.Airborne) || overheadShot;
            return DfiCommandCenter.Absolute(stand ? 4 : 1, facing);
        }

        /// <summary>
        /// The guard rule: stand-block (true) against a jump or a seen overhead (move or projectile), crouch-block
        /// (false) against everything else - the Street Fighter default, since only overheads beat a crouching block.
        /// </summary>
        public static bool StandBlock(int opponentCharacter, FighterAction action, int moveId, bool airborne)
        {
            if (airborne && action != FighterAction.Launched) return true;
            if (action != FighterAction.Attack || airborne) return false;
            var tm = Characters.Get(opponentCharacter).GetMove(moveId);
            var guard = tm.Projectile != null ? tm.Projectile.Guard : tm.Guard;
            return guard == GuardType.Overhead;
        }

        ushort Perform(DfiAction a, int facing)
        {
            cc.CommandCall(a, facing);
            held = 0;
            return cc.GetSkillKey();
        }

        ushort Hold(ushort input, int frames)
        {
            held = input;
            holdFrames = frames - 1;
            return input;
        }

        static OppView Predict(OppView o, int gravity)
        {
            // Where that opponent is now if it kept going: the sim's air step (move, then its character's gravity) for
            // ReactionFrames frames, stopping where it lands (no more drift, no falling speed: not a jump-in any more).
            for (int t = 0; t < ReactionFrames && o.Airborne; t++)
            {
                o.X += o.VelX;
                o.Y += o.VelY;
                o.VelY -= gravity;
                if (o.Y <= SimConstants.GroundY && o.VelY < 0) { o.Y = SimConstants.GroundY; o.VelX = 0; o.VelY = 0; o.Airborne = false; }
            }
            return o;
        }

        static bool GroundFree(Fighter f) =>
            !f.Airborne && (f.Action == FighterAction.Idle || f.Action == FighterAction.WalkForward ||
                            f.Action == FighterAction.WalkBackward || f.Action == FighterAction.Crouch);

        static bool GroundFreeView(OppView o) =>
            !o.Airborne && (o.Action == FighterAction.Idle || o.Action == FighterAction.WalkForward ||
                            o.Action == FighterAction.WalkBackward || o.Action == FighterAction.Crouch);

        static bool CanCancel(Fighter f, MoveBook book, out MoveDef current)
        {
            current = book.Def.GetMove(f.MoveId);
            return f.MoveConnected && !f.MoveParried && current.CancelLevel >= 0 && f.MoveFrame >= current.CancelFrame &&
                   current.Total - f.MoveFrame > 3;
        }

        // ------------------------------------------------------------------ move data

        static class DfiMovement
        {
            public static readonly DfiAction ForJump = Array.Find(DfiActions.Ground, a => a.Name == "FOR_JUMP");
            public static readonly DfiAction BackJump = Array.Find(DfiActions.Ground, a => a.Name == "BACK_JUMP");
        }

        /// <summary>A move with the action that performs it.</summary>
        internal sealed class Entry
        {
            public DfiAction Action;
            public MoveDef Def;
            public int Id;
            public int InputLag;        // frames of motion input before the move starts
            public int TimeToHit;       // from the first key to the first active frame (projectile: spawn)
            public int ReachGap;        // body gap (sub-pixels) the move connects at
            public int BlockAdvantage;  // frame advantage on block (projectiles: treated as safe at range)
            public int Damage;
        }

        /// <summary>Per-character move knowledge, computed once from the data (read-only afterwards: thread-safe).</summary>
        internal sealed class MoveBook
        {
            static readonly MoveBook[] books = Build();
            public static MoveBook Of(int characterId) => books[characterId];

            public CharacterDef Def;
            public int Front;                 // standing push box front (sub-pixels from the centre)
            public readonly List<Entry> Ground = new List<Entry>();
            public Entry Sweep;
            public DfiAction Jab, FastLow, Overhead, Fireball, AntiAir, JumpIn, ThrowA, ThrowB, CommandGrabAction;
            public MoveDef CommandGrab;
            public int ThrowRange, PokeRange, JumpInReach;

            static MoveBook[] Build()
            {
                var all = new MoveBook[Characters.Count];
                for (int c = 0; c < all.Length; c++) all[c] = new MoveBook(c);
                return all;
            }

            MoveBook(int c)
            {
                Def = Characters.Get(c);
                Front = Def.PushStand.X1;
                var actions = new List<DfiAction> { DfiActions.Super };
                actions.AddRange(DfiActions.Ground);
                foreach (var a in actions)
                {
                    int id = DfiActions.MoveIdOf(c, a);
                    if (id < 0) continue;
                    var m = Def.GetMove(id);
                    var e = new Entry { Action = a, Def = m, Id = id, InputLag = a.Directions.Length - 1 };
                    e.TimeToHit = e.InputLag + (m.Projectile != null ? m.SpawnFrame : m.FirstActiveFrame);
                    e.Damage = m.Projectile != null ? m.Projectile.Damage : m.Damage;
                    e.ReachGap = GapReach(m, Front);
                    e.BlockAdvantage = m.Projectile != null ? 0 : m.Blockstun - (m.Active - 1 + m.Recovery);
                    Ground.Add(e);
                }

                Entry Find(string name) => Ground.Find(e => e.Action.Name == name);
                ThrowA = Find("THROW_A")?.Action;
                ThrowB = Find("THROW_B")?.Action ?? ThrowA;
                ThrowA = ThrowA ?? ThrowB;
                ThrowRange = Math.Max(Find("THROW_A")?.ReachGap ?? 0, Find("THROW_B")?.ReachGap ?? 0);
                Jab = Find("CROUCH_A")?.Action ?? Find("STAND_A")?.Action;

                Entry best = null;
                foreach (var e in Ground)
                {
                    var m = e.Def;
                    if (m.Type == MoveType.Throw && m.CommandGrab && e.Action != DfiActions.Super)
                        if (CommandGrab == null || m.ThrowRange > CommandGrab.ThrowRange) { CommandGrab = m; CommandGrabAction = e.Action; }
                    if (m.Type == MoveType.Normal && m.Guard == GuardType.Low && m.FirstActiveFrame <= 7)
                        if (FastLow == null || e.TimeToHit < Find(FastLow.Name).TimeToHit) FastLow = e.Action;
                    if (m.Type != MoveType.Throw && m.Projectile == null && m.Guard == GuardType.Overhead && e.TimeToHit <= 26 && m.MeterCost == 0)
                        if (Overhead == null || e.TimeToHit < Find(Overhead.Name).TimeToHit) Overhead = e.Action;
                    if (m.Projectile != null && m.MeterCost == 0 && m.Projectile.Guard != GuardType.Overhead && m.Projectile.MaxLifetime >= 80)
                        if (Fireball == null || m.Projectile.SpeedX > Def.GetMove(Find(Fireball.Name).Id).Projectile.SpeedX) Fireball = e.Action;
                    if (m.Type == MoveType.Normal && m.Guard == GuardType.Low && m.Knockdown)
                        if (Sweep == null || e.ReachGap > Sweep.ReachGap) Sweep = e;
                    bool rising = m.Projectile == null && m.Type != MoveType.Throw && m.Hitbox.Y1 >= 140 * Px && m.FirstActiveFrame <= 9 && m.MeterCost == 0;
                    if (rising && (best == null || (m.InvulnerableEnd > 0 && best.Def.InvulnerableEnd == 0) ||
                                   (m.InvulnerableEnd > 0) == (best.Def.InvulnerableEnd > 0) && e.Damage > best.Damage))
                        best = e;
                }
                AntiAir = best?.Action;
                foreach (var e in Ground)
                    if (IsPoke(e)) PokeRange = Math.Max(PokeRange, e.ReachGap);

                // Jump-in: the most damaging air normal that hits below the body.
                int bestDamage = -1;
                foreach (var a in DfiActions.Air)
                {
                    int id = DfiActions.MoveIdOf(c, a);
                    if (id < 0) continue;
                    var m = Def.GetMove(id);
                    if (m.Type != MoveType.Normal || m.Projectile != null || m.Hitbox.IsEmpty || m.Hitbox.Y0 > 40 * Px) continue;
                    if (m.Damage > bestDamage) { bestDamage = m.Damage; JumpIn = a; JumpInReach = m.Hitbox.X1 - Front + 30 * Px; }
                }
            }

            static bool IsPoke(Entry e) =>
                e.Def.Type == MoveType.Normal && !e.Def.Knockdown && e.BlockAdvantage >= -6 && e.Def.FirstActiveFrame <= 12;

            /// <summary>Largest body gap (sub-pixels) at which the move connects.</summary>
            static int GapReach(MoveDef m, int front)
            {
                if (m.Type == MoveType.Throw) return m.ThrowRange > 0 ? m.ThrowRange : Math.Max(0, m.Hitbox.X1 - front);
                if (m.Projectile != null) return Math.Abs(m.Projectile.SpeedX) * m.Projectile.MaxLifetime;
                if (m.Hitbox.IsEmpty) return 0;
                // Forward travel before the first active frame (start velocity with friction).
                int travel = 0, v = m.StartVelX;
                for (int f = 0; f < m.FirstActiveFrame && v > 0; f++) { travel += v; v -= SimConstants.Friction; }
                return m.Hitbox.X1 + travel - front;
            }

            public bool Reaches(MoveDef m, int gap) => gap <= GapReach(m, Front);

            static int Reach(Entry e) => e.ReachGap;

            public DfiAction BestPoke(int gap)
            {
                Entry best = null;
                foreach (var e in Ground)
                    if (IsPoke(e) && Reach(e) >= gap && (best == null || PokeScore(e) > PokeScore(best))) best = e;
                return best?.Action;
            }

            // Damage, minus the risk on block and the startup.
            static int PokeScore(Entry e) => e.Damage + 3 * Math.Min(e.BlockAdvantage, 2) - e.TimeToHit;

            /// <summary>A special move that is reasonably safe on block (or a fireball-free rush) and reaches.</summary>
            public DfiAction SpecialPoke(int gap)
            {
                Entry best = null;
                foreach (var e in Ground)
                {
                    var m = e.Def;
                    if (m.Type != MoveType.Special || m.MeterCost > 0 || m.Projectile != null || e.BlockAdvantage < -8 || Reach(e) < gap) continue;
                    if (best == null || PokeScore(e) > PokeScore(best)) best = e;
                }
                return best?.Action;
            }

            /// <summary>Most damaging move that connects within `frames` at body gap `gap`.</summary>
            public DfiAction BestPunish(int frames, int gap, int meter, bool projectileOut)
            {
                Entry best = null;
                foreach (var e in Ground)
                {
                    var m = e.Def;
                    if (m.MeterCost > meter || e.TimeToHit > frames) continue;
                    if (m.Projectile != null && (projectileOut && m.MeterCost == 0)) continue;
                    if (m.Projectile != null && gap > 0 && e.TimeToHit + gap / Math.Max(Px, Math.Abs(m.Projectile.SpeedX)) > frames) continue;
                    if (m.Projectile == null && Reach(e) < gap) continue;
                    if (best == null || e.Damage > best.Damage) best = e;
                }
                return best?.Action;
            }

            /// <summary>Best special / super the current move can cancel into.</summary>
            public DfiAction BestCancel(MoveDef current, int meter, int gap, bool projectileOut, bool mustBeSafe)
            {
                Entry best = null;
                foreach (var e in Ground)
                {
                    var m = e.Def;
                    if (m.Type == MoveType.Normal || m.MotionLevel > current.CancelLevel || m.MeterCost > meter) continue;
                    if (m.Type == MoveType.Throw) continue;
                    if (m.Projectile != null && projectileOut && m.MeterCost == 0) continue;
                    if (m.Projectile == null && Reach(e) < gap) continue;
                    if (mustBeSafe && (m.MeterCost > 0 || (m.Projectile == null && e.BlockAdvantage < -3))) continue;
                    if (best == null || e.Damage > best.Damage) best = e;
                }
                return best?.Action;
            }
        }
    }
}
