// FightGame.Fighters.cs
// Contains fighter-related logic for the FightGame simulation
// Per frame fighter updates 
// Frame order for Simulate = hitstop check -> control -> physics -> projectile spawn -> pushback -> limits -> pushboxes -> camera -> projectiles -> hits



namespace DFIR.Core.Sim
{
    public sealed partial class FightGame
    {
        // Simulates one frame of the fight game, updating fighters, projectiles, and camera.
        void Simulate(bool fighting)
        {
            var s = state;
            if (s.Hitstop > 0)
            {
                s.Hitstop--;
                return;
            }

            bool tech0 = Control(0, fighting), tech1 = Control(1, fighting);
            if (tech0) ThrowTech(s.Fighters[0], s.Fighters[1]);
            if (tech1) ThrowTech(s.Fighters[1], s.Fighters[0]);
            Tick(s.Fighters[0]);
            Tick(s.Fighters[1]);
            SpawnProjectiles(0);
            SpawnProjectiles(1);
            ApplyPushback(0);
            ApplyPushback(1);
            ClampView(s.Fighters[0]);
            ClampView(s.Fighters[1]);
            ResolvePushboxes();
            UpdateCamera();
            UpdateProjectiles();
            if (fighting) ResolveCombat();
        }

        // Control

        const ushort AttackMask = (ushort)(InputBits.Punch | InputBits.Kick | InputBits.Super);

        // Handles player control input for the fighter at the given index during the fighting state.
        bool Control(int index, bool fighting)
        {
            var s = state;
            var f = s.Fighters[index];
            var o = s.Fighters[1 - index];
            var c = Def(f);

            ExpiresStates(f, o, c, fighting);

            ushort input = fighting ? f.CurrentInput : (ushort)0;
            ushort buttons = fighting ? f.BufferedButtons : (ushort)0;

            switch (f.Action)
            {
                case FighterAction.Idle:
                case FighterAction.WalkForward:
                case FighterAction.WalkBackward:
                case FighterAction.Crouch:
                    if (!f.Airborne)
                    {
                        if (o.X != f.X) f.Facing = o.X > f.X ? 1 : -1;
                        if (!fighting)
                        {
                            RoundOverPose(index, f);
                            if (f.Action != FighterAction.Idle && f.Action != FighterAction.Crouch &&
                                f.Action != FighterAction.WalkForward && f.Action != FighterAction.WalkBackward)
                                return false;
                        }
                        GroundControl(f, c, input, buttons);
                    }
                    break;

                case FighterAction.Jump:
                    if ((buttons & (ushort)InputBits.Parry) != 0) { StartParry(f, input); break; }
                    if (!f.AirAttackUsed && (buttons & AttackMask) != 0)
                    {
                        if (TrySpecial(f, c, buttons, true, -1)) { f.AirAttackUsed = true; break; }
                        int id = NormalFromButtons(c, Stance.Air, AirDirection(input, f.Facing), buttons);
                        if (id >= 0)
                        {
                            f.AirAttackUsed = true;
                            StartMove(f, id, c);
                        }
                    }
                    break;

                case FighterAction.Attack:
                    var m = c.GetMove(f.MoveId);
                    if (m.CancelLevel >= 0 && f.MoveConnected && !f.MoveParried && f.MoveFrame >= m.CancelFrame && (buttons & AttackMask) != 0)
                        TryCancel(f, c, m, input, buttons);
                    break;

                case FighterAction.Blockstun:
                    f.Crouching = Has(input, InputBits.Down);
                    break;

                case FighterAction.BeingThrown:
                    if (fighting && f.ActionFrame < SimConstants.ThrowTechFrames && !IsCommandGrab(o) &&
                    (buttons & (ushort)InputBits.Punch) != 0 && (buttons & (ushort)InputBits.Kick) != 0)
                        return true;
                    break;
            }
            return false;

        }

        // Expires the fighter's states based on action timers and conditions, transitioning to idle or other appropriate states.
        void ExpiresStates(Fighter f, Fighter o, CharacterDef c, bool fighting)
        {
            if (f.ThrowInvulnerable > 0) f.ThrowInvulnerable--;
            switch (f.Action)
            {
                case FighterAction.Attack:
                    var m = c.GetMove(f.MoveId);

                    bool grab = m.Type == MoveType.Throw && m.GrabRecovery > 0 && f.MoveConnected &&
                    o.Action != FighterAction.BeingThrown && f.MoveFrame >= f.GrabFrame + SimConstants.ThrowFrames + m.GrabRecovery;
                    if (f.MoveFrame >= m.Total || grab)
                    {
                        if (!f.Airborne) ToIdle(f);
                        else if (m.Stance != Stance.Air)
                        {
                            // Empty block for grounded moves that go into the air so they stay in recovery till landing
                        }
                        else
                        {
                            SetAction(f, FighterAction.Jump);
                            f.MoveId = -1;
                        }
                    }
                    break;

                case FighterAction.Parry:
                    if (f.ActionFrame >= SimConstants.ParryWindowFrames + SimConstants.ParryWhiffRecovery)
                    {
                        if (f.Airborne) SetAction(f, FighterAction.Jump);
                        else ToIdle(f);
                    }
                    break;
                case FighterAction.Hitstun:
                    if (f.HitstunRemaining <= 0) RecoverToIdle(f);
                    break;
                case FighterAction.Blockstun:
                    if (f.BlockstunRemaining <= 0) RecoverToIdle(f);
                    break;
                case FighterAction.Prejump:
                    if (f.ActionFrame >= SimConstants.PreJumpFrames)
                    {
                        SetAction(f, FighterAction.Jump);
                        f.Airborne = true;
                        f.AirAttackUsed = false;
                        f.VelY = f.JumpDirection == 0 ? c.JumpVelY : c.JumpForwardVelY;
                        f.VelX = f.JumpDirection * c.JumpVelX;
                        f.LandingRecovery = c.LandingFrames;
                    }
                    break;
                case FighterAction.Landing:
                    if (f.ActionFrame >= f.LandingRecovery) ToIdle(f);
                    break;
                case FighterAction.Knockdown:
                    if (f.ActionFrame >= c.KnockdownFrames) SetAction(f, FighterAction.WakeUp);
                    break;
                case FighterAction.WakeUp:
                    if (f.ActionFrame >= c.WakeUpFrames) RecoverToIdle(f);
                    break;
                case FighterAction.BeingThrown:
                    if (f.ActionFrame >= SimConstants.ThrowFrames) FinishThrow(f, o);
                    break;
            }
        }

        // Handles the fighter's ground control based on input and current state.
        void GroundControl(Fighter f, CharacterDef c, ushort input, ushort buttons)
        {
            bool up = Has(input, InputBits.Up);
            bool down = Has(input, InputBits.Down);
            bool forward = IsForward(input, f.Facing);
            bool back = IsBackward(input, f.Facing);

            if ((buttons & (ushort)InputBits.Parry) != 0)
            {
                StartParry(f, input);
                return;
            }
            if ((buttons & AttackMask) != 0)
            {
                if (TrySpecial(f, c, buttons, false, -1)) return;
                Stance stance = down ? Stance.Crouching : Stance.Standing;
                NormalDirection dir = forward ? NormalDirection.Forward : back && !down ? NormalDirection.Back : NormalDirection.Neutral;
                int id = NormalFromButtons(c, stance, dir, buttons);
                if (id >= 0)
                {
                    StartMove(f, id, c);
                    return;
                }
            }

            if (up)
            {
                SetAction(f, FighterAction.Prejump);
                f.JumpDirection = Has(input, InputBits.Right) ? 1 : Has(input, InputBits.Left) ? -1 : 0;
                f.Crouching = false;
                f.VelX = 0;
                return;
            }

            FighterAction next;
            if (down) { next = FighterAction.Crouch; f.VelX = 0; }
            else if (forward) { next = FighterAction.WalkForward; f.VelX = f.Facing * c.WalkForwardSpeed; }
            else if (back) { next = FighterAction.WalkBackward; f.VelX = -f.Facing * c.WalkBackSpeed; }
            else { next = FighterAction.Idle; f.VelX = 0; }
            f.Crouching = down;
            if (f.Action != next) SetAction(f, next);
        }

        static NormalDirection AirDirection(ushort input, int facing)
        {
            if (Has(input, InputBits.Down)) return NormalDirection.Down;
            if (Has(input, InputBits.Up)) return NormalDirection.Up;
            return IsForward(input, facing) ? NormalDirection.Forward : NormalDirection.Neutral;
        }

        static int NormalFromButtons(CharacterDef c, Stance stance, NormalDirection dir, ushort buttons)
        {
            if ((buttons & (ushort)InputBits.Kick) != 0) return c.NormalFor(stance, AttackButton.Kick, dir);
            if ((buttons & (ushort)InputBits.Punch) != 0) return c.NormalFor(stance, AttackButton.Punch, dir);
            return -1;
        }

        bool TrySpecial(Fighter f, CharacterDef c, ushort buttons, bool air, int maxLevel)
        {
            for (int i = 0; i < c.SpecialCount; i++)
            {
                var sp = c.SpecialAt(i);
                if (sp.Air != air || (buttons & ButtonBit(sp.Button)) == 0) continue;
                if (!MotionInput.Matches(f, sp.Motion)) continue;
                var m = c.GetMove(sp.MoveId);
                if (m == null || (maxLevel >= 0 && m.MotionLevel > maxLevel)) continue;
                if (f.Meter < m.MeterCost) continue;
                if (m.Projectile != null && m.MeterCost == 0 && state.Projectiles[IndexOf(f)].Active) continue;
                StartMove(f, sp.MoveId, c);
                return true;
            }
            return false;
        }

        void TryCancel(Fighter f, CharacterDef c, MoveDef current, ushort input, ushort buttons)
        {
            if (TrySpecial(f, c, buttons, f.Airborne, current.CancelLevel)) return;
            NormalDirection direction;
            Stance stance;
            if (f.Airborne) { stance = Stance.Air; direction = AirDirection(input, f.Facing); }
            else
            {
                stance = Has(input, InputBits.Down) ? Stance.Crouching : Stance.Standing;
                direction = IsForward(input, f.Facing) ? NormalDirection.Forward : NormalDirection.Neutral;
            }
            int id = NormalFromButtons(c, stance, direction, buttons);
            if (id < 0 || id == f.MoveId) return;
            var m = c.GetMove(id);
            if (m.MotionLevel <= current.CancelLevel) StartMove(f, id, c);
        }

        static ushort ButtonBit(AttackButton button)
        {
            switch (button)
            {
                case AttackButton.Kick: return (ushort)InputBits.Kick;
                case AttackButton.Super: return (ushort)InputBits.Super;
                default: return (ushort)InputBits.Punch; ;
            }
        }

        void StartMove(Fighter f, int moveId, CharacterDef c)
        {
            var m = c.GetMove(moveId);
            SetAction(f, FighterAction.Attack);
            f.MoveId = moveId;
            f.MoveFrame = 0;
            f.MoveConnected = false;
            f.MoveParried = false;
            f.BufferedButtons = 0;
            f.BufferTimer = 0;
            AddMeter(f, m.MeterOnStart);
            if (!f.Airborne)
            {
                f.VelX = 0;
                f.Crouching = m.Stance == Stance.Crouching;
            }
            f.LandingRecovery = m.LandingRecovery > 0 ? m.LandingRecovery : c.LandingFrames;
        }

        static void StartParry(Fighter f, ushort input)
        {
            SetAction(f, FighterAction.Parry);
            f.ParryLow = !f.Airborne && Has(input, InputBits.Down);
            f.Crouching = f.ParryLow;
            f.BufferedButtons = 0;
            f.BufferTimer = 0;
            if (!f.Airborne) f.VelX = 0;
        }

        static void AddMeter(Fighter f, int amount)
        {
            int m = f.Meter + amount;
            if (m < 0) m = 0;
            if (m > SimConstants.MaxMeter) m = SimConstants.MaxMeter;
            f.Meter = m;
        }

        void RoundOverPose(int index, Fighter f)
        {
            var s = state;
            if (s.PhaseFrame < SimConstants.WinPauseFrames || f.Action != FighterAction.Idle) return;
            if (s.Phase != MatchPhase.RoundOver && s.Phase != MatchPhase.MatchOver) return;
            Outcome w = s.RoundWinners[s.RoundIndex];
            Outcome me = index == 0 ? Outcome.P1 : Outcome.P2;
            if (w == me) SetAction(f, FighterAction.Win);
            else if (s.RoundCause[s.RoundIndex] == RoundEndCause.Timeout) SetAction(f, FighterAction.TimeLose);
            f.VelX = 0;
        }

        // Updates the fighter's state each frame, including movement, gravity, and action timers.
        void Tick(Fighter f)
        {
            var c = Def(f);
            f.ActionFrame++;
            if (f.Action == FighterAction.Attack)
            {
                f.MoveFrame++;
                var m = c.GetMove(f.MoveId);
                if (f.MoveFrame == 1)
                {
                    if (m.StartVelX != 0) f.VelX = f.Facing * m.StartVelX;
                    if (m.StartVelY != 0)
                    {
                        f.VelY += m.StartVelY;
                        if (!f.Airborne && f.VelY > 0)
                        {
                            f.Airborne = true;
                            f.Crouching = false;
                        }
                    }
                }
            }
            if (f.Action == FighterAction.Hitstun && f.HitstunRemaining > 0) f.HitstunRemaining--;
            if (f.Action == FighterAction.Blockstun && f.BlockstunRemaining > 0) f.BlockstunRemaining--;

            if (f.Airborne)
            {
                f.X += f.VelX;
                f.Y += f.VelY;
                f.VelY -= c.Gravity;
                if (f.Y <= SimConstants.GroundY && f.VelY < 0) Land(f);
            }
            else
            {
                f.X += f.VelX;
                if (f.Action == FighterAction.Attack || f.Action == FighterAction.Landing)
                {
                    if (f.VelX > 0) f.VelX = f.VelX > SimConstants.Friction ? f.VelX - SimConstants.Friction : 0;
                    else if (f.VelX < 0) f.VelX = -f.VelX > SimConstants.Friction ? f.VelX + SimConstants.Friction : 0;
                }
            }
        }

        void Land(Fighter f)
        {
            f.Y = SimConstants.GroundY;
            f.VelX = 0;
            f.VelY = 0;
            f.Airborne = false;
            f.AirAttackUsed = false;
            f.Crouching = false;
            switch (f.Action)
            {
                case FighterAction.Launched:
                    SetAction(f, f.IsKO ? FighterAction.KO : FighterAction.Knockdown);
                    f.JuggleCount = 0;
                    break;
                case FighterAction.KO:
                case FighterAction.BeingThrown:
                    break;
                case FighterAction.Attack when Def(f).GetMove(f.MoveId).Stance != Stance.Air:
                    break;
                default:
                    SetAction(f, FighterAction.Landing);
                    f.MoveId = -1;
                    f.MoveFrame = 0;
                    break;
            }
        }


        // Positioning 

        void ApplyPushback(int index)
        {
            var f = state.Fighters[index];
            if (f.PushbackRemaining == 0) return;
            if (f.Airborne)
            {
                f.PushbackRemaining = 0;
                return;
            }
            int rem = f.PushbackRemaining;
            int mag = Abs(rem) / SimConstants.PushbackDivisor;
            if (mag < SimConstants.PushbackMin) mag = SimConstants.PushbackMin;
            if (mag > Abs(rem)) mag = Abs(rem);
            int step = rem > 0 ? mag : -mag;
            f.PushbackRemaining -= step;
            int before = f.X;
            f.X += step;
            ClampView(f);
            int leftover = step - (f.X - before);
            if (leftover != 0 && f.PushbackTransfers)
            {
                var o = state.Fighters[1 - index];
                if (!o.Airborne)
                {
                    o.X -= leftover;
                    ClampView(o);
                }
            }
        }

        // Clamps the fighter's X position within the camera view and stage boundaries.
        void ClampView(Fighter f)
        {
            int lo = state.CameraX - SimConstants.CameraHalfWidth + SimConstants.EdgeMargin;
            int hi = state.CameraX + SimConstants.CameraHalfWidth - SimConstants.EdgeMargin;
            if (lo < SimConstants.EdgeMargin) lo = SimConstants.EdgeMargin;
            if (hi > SimConstants.StageWidth - SimConstants.EdgeMargin) hi = SimConstants.StageWidth - SimConstants.EdgeMargin;
            if (f.X < lo) f.X = lo;
            else if (f.X > hi) f.X = hi;
        }

        void ResolvePushboxes()
        {
            var a = state.Fighters[0];
            var b = state.Fighters[1];
            for (int pass = 0; pass < 2; pass++)
            {
                Box pa = PushboxWorld(a), pb = PushboxWorld(b);
                if (!pa.Overlaps(pb)) return;

                int dir;
                if (a.X < b.X) dir = -1;
                else if (a.X > b.X) dir = 1;
                else dir = a.Facing > 0 ? -1 : 1;
                int overlap = dir < 0 ? pa.X1 - pb.X0 : pb.X1 - pa.X0;
                if (overlap <= 0) return;

                if (pass == 0)
                {
                    int half = (overlap + 1) / 2;
                    a.X += dir * half;
                    b.X -= dir * half;
                }
                else
                {
                    int ax = a.X;
                    a.X += dir * overlap;
                    ClampView(a);
                    int leftover = overlap - Abs(a.X - ax);
                    b.X -= dir * leftover;
                }
                ClampView(a);
                ClampView(b);
            }
        }

        void UpdateCamera()
        {
            var s = state;
            int mid = s.Fighters[0].X + (s.Fighters[1].X - s.Fighters[0].X) / 2;
            if (mid < SimConstants.CameraMinX) mid = SimConstants.CameraMinX;
            if (mid > SimConstants.CameraMaxX) mid = SimConstants.CameraMaxX;
            state.CameraX = mid;
        }

        // helpers 

        static void SetAction(Fighter f, FighterAction a)
        {
            f.Action = a;
            f.ActionFrame = 0;
        }

        static void RecoverToIdle(Fighter f)
        {
            ToIdle(f);
            f.ThrowInvulnerable = SimConstants.ThrowInvulnerableFrames;
        }

        static void ToIdle(Fighter f)
        {
            SetAction(f, FighterAction.Idle);
            f.MoveId = -1;
            f.MoveFrame = 0;
            f.MoveConnected = false;
            f.MoveParried = false;
            f.HitstunRemaining = 0;
            f.BlockstunRemaining = 0;
            f.ComboCount = 0;
            f.ComboDamage = 0;
            f.VelX = 0;
        }

        int IndexOf(Fighter f) => ReferenceEquals(f, state.Fighters[0]) ? 0 : 1;

        static bool Has(ushort input, InputBits bit) => (input & (ushort)bit) != 0;

        internal static bool IsForward(ushort input, int facing) => facing >= 0 ? Has(input, InputBits.Right) : Has(input, InputBits.Left);

        internal static bool IsBackward(ushort input, int facing) => facing >= 0 ? Has(input, InputBits.Left) : Has(input, InputBits.Right);

        static int Abs(int v) => v < 0 ? -v : v;

        Box PushboxWorld(Fighter f)
        {
            var c = Def(f);
            Box local = f.Airborne ? c.PushAir : f.Crouching ? c.PushCrouch : c.PushStand;
            if (f.Action == FighterAction.Attack)
            {
                var m = c.GetMove(f.MoveId);
                if (!m.BodyBox.IsEmpty) local = m.BodyBox;
            }
            return local.ToWorld(f.X, f.Y, f.Facing);

        }

    }
}