// PersonaAi.cs
// Stand-in "players" for the rollback prediction experiments (Tools/RollbackLab). Each persona plays with its
// own consistent habits, at the game-plan level (preferred range, favourite moves, wake-up option) and at the
// input level (how long it holds buttons, how fast it enters motions, what it holds while waiting, how often it
// re-decides). A player profile should learn those habits, and a profile learned from other personas should
// not fit them as well. That is what makes them useful for checking that profile-based prediction works.
//
// Written for ZEN (Hadoken / Shoryuken / Tatsumaki), but the inputs are generic DareFightingICE commands, so
// the personas also run on the other characters. Integer-only and seeded, like every built-in AI.
//
// Two controls, not personas:
//   METRONOME  plays a fixed 96-frame input loop and ignores the game: a player profile should predict it almost
//              perfectly, a profile of other players should not.
//   NOISE      memoryless: every frame, with probability 1/8, a new random input, otherwise the same one. Nothing
//              about it is predictable beyond "it usually keeps its input", so no profile should beat STANDARD (and
//              a good one should not be worse). The built-in RANDOM is NOT such a control: its button presses
//              always last exactly one frame, which a profile can learn.
//
// Generated players GEN1, GEN2, ... (PersonaAi.Generated): an archetype (one of the five personas below) with
// per-player variation: reaction speed, button hold, motion speed, idle input, walk lengths, defence and the
// weights of every option. Players of one archetype resemble each other the way real players of one character do,
// which is the situation a CHARACTER profile is meant for; the hand-made personas are deliberately far apart.
//
// Not on the character select list by default; call PersonaAi.RegisterAll() to add them.

using System;
using DFIR.Core.Sim;

namespace DFIR.Core.AI
{
    public enum PersonaOption : byte
    {
        Wait, WalkIn, WalkBack, CrouchBlock, StandBlock,
        Jab, CrouchJab, CrouchShort, Kick, Sweep, Throw, TickThrow, JabString,
        Hadoken, Shoryuken, Tatsumaki, JumpIn, JumpBack, Shimmy, Mash, Super,
    }

    public enum PersonaIdle : byte { Neutral, Forward, Back, DownBack }

    public sealed class PersonaStyle
    {
        public string Name;
        /// <summary>Frames between decisions (the idle input is held in between).</summary>
        public int ReactMin, ReactMax;
        /// <summary>What it holds while it isn't doing anything else.</summary>
        public PersonaIdle Idle;
        /// <summary>Frames a button stays pressed.</summary>
        public int ButtonHold = 1;
        /// <summary>Frames per direction of a motion input.</summary>
        public int MotionStep = 1;
        public int WalkMin = 8, WalkMax = 16;
        public int BlockPercent, ParryPercent, AntiAirPercent, TechPercent;
        public bool CrouchBlocks = true;
        /// <summary>Range bands in pixels: close below CloseRange, far from FarRange.</summary>
        public int CloseRange = 95, FarRange = 280;
        public int ShimmyPeriod = 8;
        public (PersonaOption option, int weight)[] Close, Mid, Far, WakeUp;
    }

    public sealed class PersonaAi : IFighterAI
    {
        public static readonly string[] Names = { "RUSHDOWN", "ZONER", "TURTLE", "SHIMMY", "MASHER", "METRONOME", "NOISE" };

        /// <summary>Creates a persona by name (case-insensitive); null if unknown.</summary>
        public static IFighterAI Create(string name)
        {
            switch ((name ?? "").ToUpperInvariant())
            {
                case "RUSHDOWN": return new PersonaAi(Rushdown());
                case "ZONER": return new PersonaAi(Zoner());
                case "TURTLE": return new PersonaAi(Turtle());
                case "SHIMMY": return new PersonaAi(ShimmyStyle());
                case "MASHER": return new PersonaAi(Masher());
                case "METRONOME": return new MetronomeAi();
                case "NOISE": return new NoiseAi();
            }
            string n = (name ?? "").ToUpperInvariant();
            if (n.StartsWith("GEN", StringComparison.Ordinal) && int.TryParse(n.Substring(3), out int id) && id > 0)
                return new PersonaAi(Generated(id));
            return null;
        }

        /// <summary>A generated player: archetype (id - 1) % 5 with seeded per-player variation. Same id, same player.</summary>
        public static PersonaStyle Generated(int id)
        {
            uint r = (uint)id * 2654435761u ^ 0xA5A5F00Du;
            if (r == 0) r = 1;
            uint Next() { r ^= r << 13; r ^= r >> 17; r ^= r << 5; return r; }
            int Between(int min, int max) => min + (int)(Next() % (uint)(max - min + 1));
            int Scale(int x) => Math.Max(1, x * Between(50, 150) / 100);   // 0.5x .. 1.5x

            PersonaStyle b;
            switch ((id - 1) % 5)
            {
                case 0: b = Rushdown(); break;
                case 1: b = Zoner(); break;
                case 2: b = Turtle(); break;
                case 3: b = ShimmyStyle(); break;
                default: b = Masher(); break;
            }
            b.Name = "GEN" + id;
            int spread = b.ReactMax - b.ReactMin;   // the archetype's, before ReactMin changes
            int react = Scale(b.ReactMin);
            b.ReactMin = react;
            b.ReactMax = react + Between(0, Math.Max(1, spread + 2));
            b.ButtonHold = Math.Max(1, Math.Min(8, b.ButtonHold + Between(-2, 2)));
            b.MotionStep = Math.Max(1, Math.Min(4, b.MotionStep + Between(-1, 1)));
            b.WalkMin = Scale(b.WalkMin);
            b.WalkMax = b.WalkMin + Between(0, 12);
            b.ShimmyPeriod = Between(5, 12);
            if (Next() % 4u == 0) b.Idle = (PersonaIdle)(Next() % 4u);
            b.BlockPercent = Math.Min(95, Scale(b.BlockPercent));
            b.ParryPercent = Math.Min(60, b.ParryPercent * Between(50, 150) / 100);
            b.AntiAirPercent = Math.Min(90, Scale(b.AntiAirPercent));
            b.TechPercent = Math.Min(90, Scale(b.TechPercent));
            b.CloseRange = Between(85, 105);
            b.FarRange = Between(220, 320);
            var tables = new[] { b.Close, b.Mid, b.Far, b.WakeUp };
            foreach (var t in tables)
                for (int i = 0; i < t.Length; i++) t[i].weight = Scale(t[i].weight);
            return b;
        }

        /// <summary>Adds every persona to the AI registry (so it can be picked on character select).</summary>
        public static void RegisterAll()
        {
            foreach (var n in Names) { string name = n; AiRegistry.Register(name, () => Create(name)); }
        }

        // ---------------- the personas ----------------

        static PersonaStyle Rushdown() => new PersonaStyle
        {
            Name = "RUSHDOWN", ReactMin = 6, ReactMax = 10, Idle = PersonaIdle.Forward, ButtonHold = 3, MotionStep = 1,
            WalkMin = 10, WalkMax = 18, BlockPercent = 55, ParryPercent = 5, AntiAirPercent = 35, TechPercent = 40,
            Close = new[] { (PersonaOption.JabString, 30), (PersonaOption.Throw, 25), (PersonaOption.CrouchShort, 15),
                            (PersonaOption.Tatsumaki, 15), (PersonaOption.Shoryuken, 5), (PersonaOption.TickThrow, 10) },
            Mid = new[] { (PersonaOption.WalkIn, 55), (PersonaOption.JumpIn, 25), (PersonaOption.Tatsumaki, 10), (PersonaOption.Kick, 10) },
            Far = new[] { (PersonaOption.WalkIn, 70), (PersonaOption.JumpIn, 20), (PersonaOption.Hadoken, 10) },
            WakeUp = new[] { (PersonaOption.Shoryuken, 60), (PersonaOption.Throw, 20), (PersonaOption.CrouchBlock, 20) },
        };

        static PersonaStyle Zoner() => new PersonaStyle
        {
            Name = "ZONER", ReactMin = 12, ReactMax = 18, Idle = PersonaIdle.Back, ButtonHold = 6, MotionStep = 3,
            WalkMin = 12, WalkMax = 24, BlockPercent = 75, ParryPercent = 10, AntiAirPercent = 70, TechPercent = 25,
            CrouchBlocks = false,
            Close = new[] { (PersonaOption.Shoryuken, 25), (PersonaOption.JumpBack, 30), (PersonaOption.Sweep, 20), (PersonaOption.StandBlock, 25) },
            Mid = new[] { (PersonaOption.Hadoken, 35), (PersonaOption.WalkBack, 40), (PersonaOption.Kick, 10), (PersonaOption.JumpBack, 15) },
            Far = new[] { (PersonaOption.Hadoken, 65), (PersonaOption.Wait, 25), (PersonaOption.Super, 10) },
            WakeUp = new[] { (PersonaOption.StandBlock, 70), (PersonaOption.JumpBack, 30) },
        };

        static PersonaStyle Turtle() => new PersonaStyle
        {
            Name = "TURTLE", ReactMin = 16, ReactMax = 24, Idle = PersonaIdle.DownBack, ButtonHold = 2, MotionStep = 2,
            WalkMin = 6, WalkMax = 10, BlockPercent = 90, ParryPercent = 30, AntiAirPercent = 50, TechPercent = 50,
            Close = new[] { (PersonaOption.CrouchShort, 30), (PersonaOption.Throw, 15), (PersonaOption.Sweep, 15), (PersonaOption.CrouchBlock, 40) },
            Mid = new[] { (PersonaOption.CrouchBlock, 60), (PersonaOption.Kick, 15), (PersonaOption.WalkIn, 25) },
            Far = new[] { (PersonaOption.WalkIn, 50), (PersonaOption.CrouchBlock, 30), (PersonaOption.Hadoken, 20) },
            WakeUp = new[] { (PersonaOption.CrouchBlock, 80), (PersonaOption.Throw, 20) },
        };

        static PersonaStyle ShimmyStyle() => new PersonaStyle
        {
            Name = "SHIMMY", ReactMin = 8, ReactMax = 8, Idle = PersonaIdle.Neutral, ButtonHold = 4, MotionStep = 1,
            WalkMin = 8, WalkMax = 8, BlockPercent = 60, ParryPercent = 15, AntiAirPercent = 40, TechPercent = 35,
            ShimmyPeriod = 8, CloseRange = 90, FarRange = 240,
            Close = new[] { (PersonaOption.TickThrow, 35), (PersonaOption.Shimmy, 25), (PersonaOption.Sweep, 20), (PersonaOption.Jab, 20) },
            Mid = new[] { (PersonaOption.Shimmy, 50), (PersonaOption.Sweep, 20), (PersonaOption.JumpIn, 15), (PersonaOption.WalkIn, 15) },
            Far = new[] { (PersonaOption.WalkIn, 60), (PersonaOption.Shimmy, 25), (PersonaOption.Hadoken, 15) },
            WakeUp = new[] { (PersonaOption.Jab, 40), (PersonaOption.JumpBack, 30), (PersonaOption.StandBlock, 30) },
        };

        static PersonaStyle Masher() => new PersonaStyle
        {
            Name = "MASHER", ReactMin = 3, ReactMax = 5, Idle = PersonaIdle.Neutral, ButtonHold = 1, MotionStep = 1,
            WalkMin = 4, WalkMax = 12, BlockPercent = 25, ParryPercent = 0, AntiAirPercent = 20, TechPercent = 60,
            Close = new[] { (PersonaOption.Mash, 50), (PersonaOption.Kick, 15), (PersonaOption.Shoryuken, 20), (PersonaOption.Throw, 15) },
            Mid = new[] { (PersonaOption.WalkIn, 45), (PersonaOption.JumpIn, 35), (PersonaOption.Tatsumaki, 20) },
            Far = new[] { (PersonaOption.JumpIn, 40), (PersonaOption.WalkIn, 40), (PersonaOption.Hadoken, 20) },
            WakeUp = new[] { (PersonaOption.Shoryuken, 50), (PersonaOption.Mash, 50) },
        };

        // ---------------- engine ----------------

        const int Px = SimConstants.SubPixelsPerPixel;
        const int QueueSize = 64;
        const ushort Up = (ushort)InputBits.Up, Down = (ushort)InputBits.Down;
        const ushort P = (ushort)InputBits.Punch, K = (ushort)InputBits.Kick;
        const ushort S = (ushort)InputBits.Super, ParryBit = (ushort)InputBits.Parry;

        readonly PersonaStyle style;
        readonly ushort[] queue = new ushort[QueueSize];
        int queueHead, queueCount;
        int player;
        uint rng;
        ushort held;
        int holdFrames;
        bool wasDown;
        int techThrowId = -1;
        bool techThis;
        ushort fwd, back;

        public PersonaAi(PersonaStyle style) { this.style = style ?? throw new ArgumentNullException(nameof(style)); }

        public string Name => style.Name;
        public PersonaStyle Style => style;

        public void Reset(int playerIndex, int seed)
        {
            lastFrame = -1;
            player = playerIndex;
            uint nameHash = 2166136261u;   // FNV-1a (string.GetHashCode is randomised per process)
            foreach (char c in style.Name) nameHash = (nameHash ^ c) * 16777619u;
            rng = (uint)seed * 2246822519u + 0x85EBCA6Bu + (uint)playerIndex * 6151u + nameHash;
            if (rng == 0) rng = 1;
            queueHead = queueCount = 0;
            held = 0;
            holdFrames = 0;
            wasDown = false;
            techThrowId = -1;
        }

        uint Next() { rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5; return rng; }
        int Percent() => (int)(Next() % 100u);
        int Range(int min, int max) => max <= min ? min : min + (int)(Next() % (uint)(max - min + 1));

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
                wasDown = false;
                return 0;
            }
            var me = s.Fighters[player];
            var them = s.Fighters[1 - player];
            fwd = (ushort)(me.Facing > 0 ? InputBits.Right : InputBits.Left);
            back = (ushort)(me.Facing > 0 ? InputBits.Left : InputBits.Right);

            if (me.Action == FighterAction.BeingThrown)
            {
                queueCount = 0; holdFrames = 0;
                int throwId = s.Frame - me.ActionFrame;
                if (techThrowId != throwId)
                {
                    techThrowId = throwId;
                    var grab = them.Action == FighterAction.Attack ? Characters.Get(them.CharacterId).GetMove(them.MoveId) : null;
                    techThis = grab != null && !grab.CommandGrab && Percent() < style.TechPercent;
                }
                return techThis ? ThrowTech.Key(me) : (ushort)0;
            }

            bool down = me.Action == FighterAction.Knockdown || me.Action == FighterAction.WakeUp || me.Action == FighterAction.Launched;
            if (down) { wasDown = true; queueCount = 0; holdFrames = 0; return 0; }
            bool free = CanAct(me);
            if (wasDown && free)
            {
                wasDown = false;
                Do(Pick(style.WakeUp), s, me);
                return Emit();
            }

            if (me.HitstunRemaining > 0 || me.BlockstunRemaining > 0)
            {
                queueCount = 0; holdFrames = 0;   // the cut-off option is stale: guard, then decide afresh
                if (me.Action == FighterAction.Hitstun) wasDown = false;   // hit by a meaty: the wake-up moment is gone
                return BlockInput(false);
            }
            if (queueCount > 0) return Pop();
            if (holdFrames > 0) { holdFrames--; return held; }
            if (!free) return 0;

            int dist = Math.Abs(them.X - me.X) / Px;
            var theirDef = Characters.Get(them.CharacterId);

            // Defence against an attack it sees coming (decided once per decision, so slow personas react late).
            if (them.Action == FighterAction.Attack && dist < 260)
            {
                var tm = theirDef.GetMove(them.MoveId);
                int framesToHit = tm.Startup + 1 - them.MoveFrame;
                if (tm.Type != MoveType.Throw && framesToHit >= 1 && framesToHit <= 5 && Percent() < style.ParryPercent)
                {
                    Push((ushort)(ParryBit | (tm.Guard == GuardType.Low ? Down : 0)));
                    Push(0);
                    return Pop();
                }
                if (Percent() < style.BlockPercent)
                {
                    bool high = tm.Guard == GuardType.Overhead || them.Airborne;
                    Hold(BlockInput(high), Range(style.ReactMin, style.ReactMax));
                    return held;
                }
            }

            // Anti-air.
            if (them.Airborne && them.VelY < 0 && dist < 180 && Percent() < style.AntiAirPercent)
            {
                Do(PersonaOption.Shoryuken, s, me);
                return Emit();
            }

            var shot = s.Projectiles[1 - player];
            if (shot.Active && (shot.VelX > 0) == (shot.X < me.X) && Math.Abs(shot.X - me.X) / Px < 200 && Percent() < style.BlockPercent)
            {
                Hold(BlockInput(AiShots.Guard(s, 1 - player) == GuardType.Overhead), Range(style.ReactMin, style.ReactMax));
                return held;
            }

            var table = dist < style.CloseRange ? style.Close : dist < style.FarRange ? style.Mid : style.Far;
            Do(Pick(table), s, me);
            return Emit();
        }

        ushort Emit()
        {
            if (queueCount > 0) return Pop();
            if (holdFrames > 0) { holdFrames--; return held; }
            return IdleInput();
        }

        ushort IdleInput()
        {
            switch (style.Idle)
            {
                case PersonaIdle.Forward: return fwd;
                case PersonaIdle.Back: return back;
                case PersonaIdle.DownBack: return (ushort)(Down | back);
                default: return 0;
            }
        }

        ushort BlockInput(bool high) => high || !style.CrouchBlocks ? back : (ushort)(Down | back);

        PersonaOption Pick((PersonaOption option, int weight)[] table)
        {
            int total = 0;
            foreach (var e in table) total += e.weight;
            int r = (int)(Next() % (uint)Math.Max(1, total));
            foreach (var e in table) { if (r < e.weight) return e.option; r -= e.weight; }
            return table[table.Length - 1].option;
        }

        void Do(PersonaOption o, GameState s, Fighter me)
        {
            int bh = style.ButtonHold;
            switch (o)
            {
                case PersonaOption.Wait: Hold(IdleInput(), Range(style.ReactMin, style.ReactMax)); return;
                case PersonaOption.WalkIn: Hold(fwd, Range(style.WalkMin, style.WalkMax)); return;
                case PersonaOption.WalkBack: Hold(back, Range(style.WalkMin, style.WalkMax)); return;
                case PersonaOption.CrouchBlock: Hold((ushort)(Down | back), Range(style.ReactMin, style.ReactMax) + 8); return;
                case PersonaOption.StandBlock: Hold(back, Range(style.ReactMin, style.ReactMax) + 8); return;
                case PersonaOption.Jab: Button(0, P, bh); break;
                case PersonaOption.CrouchJab: Push(Down); Button(Down, P, bh); break;
                case PersonaOption.CrouchShort: Push(Down); Button(Down, K, bh); break;
                case PersonaOption.Kick: Button(0, K, bh); break;
                case PersonaOption.Sweep: Push(Down); Button((ushort)(Down | fwd), K, bh); break;
                case PersonaOption.Throw: Button(back, Percent() < 50 ? P : K, bh); break;
                case PersonaOption.TickThrow:
                    Button(0, P, bh); Repeat(0, 3); Repeat(fwd, 4); Button(back, P, bh); break;
                case PersonaOption.JabString:
                    Push(Down); Button(Down, P, bh); Repeat(Down, 2); Button(Down, P, bh); Repeat(Down, 2); Button(Down, K, bh); break;
                case PersonaOption.Hadoken: Motion(Down, (ushort)(Down | fwd), fwd, Percent() < 70 ? P : K); break;
                case PersonaOption.Shoryuken: Motion(fwd, Down, (ushort)(Down | fwd), P); break;
                case PersonaOption.Tatsumaki: Motion(Down, (ushort)(Down | back), back, K); break;
                case PersonaOption.JumpIn: Repeat((ushort)(Up | fwd), 2); Repeat(0, 14); Button(0, K, bh); break;
                case PersonaOption.JumpBack: Repeat((ushort)(Up | back), 2); break;
                case PersonaOption.Shimmy:
                    for (int i = 0; i < 2; i++) { Repeat(fwd, style.ShimmyPeriod); Repeat(back, style.ShimmyPeriod); }
                    break;
                case PersonaOption.Mash:
                    for (int i = 0; i < 4; i++) { Push(P); Push(0); }
                    break;
                case PersonaOption.Super:
                    if (me.Meter >= Characters.Get(me.CharacterId).GetMove(DFIMoves.Super).MeterCost)
                    { Push(Down); Motion(Down, (ushort)(Down | fwd), fwd, S); }
                    else Hold(IdleInput(), style.ReactMin);
                    break;
            }
            // Pause before the next decision: the persona's reaction gap, holding its idle input.
            Hold(IdleInput(), Range(style.ReactMin, style.ReactMax) / 2);
        }

        void Button(ushort dir, ushort button, int frames)
        {
            for (int i = 0; i < Math.Max(1, frames); i++) Push((ushort)(dir | button));
            Push(dir);
        }

        void Repeat(ushort input, int frames) { for (int i = 0; i < frames; i++) Push(input); }

        void Motion(ushort first, ushort second, ushort last, ushort button)
        {
            Repeat(first, style.MotionStep);
            Repeat(second, style.MotionStep);
            Repeat(last, Math.Max(1, style.MotionStep - 1));
            Button(last, button, style.ButtonHold);
            Push(0);
        }

        void Push(ushort input)
        {
            if (queueCount == QueueSize) return;
            queue[(queueHead + queueCount) % QueueSize] = input;
            queueCount++;
        }

        ushort Pop()
        {
            ushort q = queue[queueHead];
            queueHead = (queueHead + 1) % QueueSize;
            queueCount--;
            return q;
        }

        void Hold(ushort input, int frames) { held = input; holdFrames = frames; }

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
    }

    /// <summary>Control "player": a fixed 96-frame input loop that ignores the game.</summary>
    public sealed class MetronomeAi : IFighterAI
    {
        static readonly (InputBits input, int frames)[] Script =
        {
            (InputBits.Right, 20), (InputBits.None, 6), (InputBits.Punch, 3), (InputBits.None, 9),
            (InputBits.Down, 12), (InputBits.Down | InputBits.Kick, 2), (InputBits.Down, 4), (InputBits.None, 5),
            (InputBits.Left, 16), (InputBits.Up, 2), (InputBits.None, 13), (InputBits.Kick, 4),
        };
        static readonly ushort[] loop = BuildLoop();
        int player, frame;

        static ushort[] BuildLoop()
        {
            int n = 0;
            foreach (var e in Script) n += e.frames;
            var l = new ushort[n];
            int i = 0;
            foreach (var e in Script) for (int k = 0; k < e.frames; k++) l[i++] = (ushort)e.input;
            return l;
        }

        public string Name => "METRONOME";
        public void Reset(int playerIndex, int seed) { player = playerIndex; frame = 0; lastFrame = -1; }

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
            if (s.Phase != MatchPhase.Fighting) return 0;
            ushort input = loop[frame++ % loop.Length];
            // Absolute directions in the script assume facing right; mirror them when facing left.
            if (s.Fighters[player].Facing < 0)
            {
                bool l = (input & (ushort)InputBits.Left) != 0, r = (input & (ushort)InputBits.Right) != 0;
                input &= unchecked((ushort)~(InputBits.Left | InputBits.Right));
                if (l) input |= (ushort)InputBits.Right;
                if (r) input |= (ushort)InputBits.Left;
            }
            return input;
        }
    }

    /// <summary>Control "player": memoryless random input (see the file header).</summary>
    public sealed class NoiseAi : IFighterAI
    {
        static readonly ushort[] Symbols =
        {
            0, (ushort)InputBits.Left, (ushort)InputBits.Right, (ushort)InputBits.Down,
            (ushort)(InputBits.Down | InputBits.Left), (ushort)(InputBits.Down | InputBits.Right), (ushort)InputBits.Up,
            (ushort)InputBits.Punch, (ushort)InputBits.Kick, (ushort)(InputBits.Down | InputBits.Punch),
            (ushort)(InputBits.Down | InputBits.Kick), (ushort)(InputBits.Left | InputBits.Punch),
        };
        uint rng;
        ushort current;

        public string Name => "NOISE";

        public void Reset(int playerIndex, int seed)
        {
            lastFrame = -1;
            rng = (uint)seed * 3266489917u + 374761393u + (uint)playerIndex * 668265263u;
            if (rng == 0) rng = 1;
            current = 0;
        }

        uint Next() { rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5; return rng; }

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
            if (s.Phase != MatchPhase.Fighting) return 0;
            if (Next() % 8u == 0) current = Symbols[Next() % (uint)Symbols.Length];
            return current;
        }
    }
}
