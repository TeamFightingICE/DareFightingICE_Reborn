// FightGame.Combat.cs
// Hit detection and combat resolution logic for the FightGame simulation

using System.Runtime.ExceptionServices;

namespace DFIR.Core.Sim
{
    public sealed partial class FightGame
    {
        struct HitParams
        {
            public int Damage, Chip, Hitstun, Blockstun, Hitstop, HitPushback, BlockPushback, LaunchY;
            public int MeterOnHit, MeterOnBlock, MeterGain;
            public GuardType Guard;
            public bool Knockdown;
            public HitStrength Strength;
            public bool FromProjectile;

            public static HitParams FromMove(MoveDef m)
            {
                return new HitParams
                {
                    Damage = m.Damage,
                    Chip = m.Chip,
                    Hitstun = m.Hitstun,
                    Blockstun = m.Blockstun,
                    Hitstop = m.Hitstop,
                    HitPushback = m.HitPushback,
                    BlockPushback = m.BlockPushback,
                    LaunchY = m.LaunchVelY,
                    MeterOnHit = m.MeterOnHit,
                    MeterOnBlock = m.MeterOnBlock,
                    MeterGain = m.MeterGain,
                    Guard = m.Guard,
                    Knockdown = m.Knockdown,
                    Strength = m.Strength,
                    FromProjectile = false,
                };
            }

            public static HitParams FromProjectileDef(MoveDef m)
            {
                var p = m.Projectile;
                return new HitParams
                {
                    Damage = p.Damage,
                    Chip = p.Chip,
                    Hitstun = p.Hitstun,
                    Blockstun = p.Blockstun,
                    Hitstop = p.Hitstop,
                    HitPushback = p.HitPushback,
                    BlockPushback = p.BlockPushback,
                    LaunchY = p.LaunchVelY,
                    MeterOnHit = m.MeterOnHit,
                    MeterOnBlock = m.MeterOnBlock,
                    MeterGain = m.MeterGain,
                    Guard = p.Guard,
                    Knockdown = p.Knockdown,
                    Strength = HitStrength.Special,
                    FromProjectile = true,
                };
            }
        }
        struct PendingHit
        {
            public bool Valid;
            public bool Blocked;
            public bool Parried;
            public int Attacker;
            public HitParams Params;
            public int AwayDirection;
            public int HitX, HitY;
        }

        void ResolveCombat()
        {
            var s = state;
            PendingHit strike0 = DetectStrike(0), strike1 = DetectStrike(1);
            PendingHit projectile0 = DetectProjectileHit(0), projectile1 = DetectProjectileHit(1);
            bool throw0 = DetectThrow(0), throw1 = DetectThrow(1);

            bool hit0 = false, hit1 = false;

            if (strike0.Valid) { Resolve(s.Fighters[1], strike0); s.Fighters[0].MoveConnected = true; s.Fighters[0].MoveParried = strike0.Parried; hit1 = true; }
            if (strike1.Valid) { Resolve(s.Fighters[0], strike1); s.Fighters[1].MoveConnected = true; s.Fighters[1].MoveParried = strike1.Parried; hit0 = true; }

            if (projectile0.Valid && !hit1) { s.Projectiles[0].Active = false; Resolve(s.Fighters[1], projectile0); ProjectileConnected(0, projectile0); hit1 = true; }
            if (projectile1.Valid && !hit0) { s.Projectiles[1].Active = false; Resolve(s.Fighters[0], projectile1); ProjectileConnected(1, projectile1); hit0 = true; }

            bool t0 = throw0 && !hit0 && !hit1;
            bool t1 = throw1 && !hit0 && !hit1;
            if (t0 && t1) ThrowTech(s.Fighters[1], s.Fighters[0], bothThrew: true);
            else if (t0) ConnectThrow(s.Fighters[0], s.Fighters[1]);
            else if (t1) ConnectThrow(s.Fighters[1], s.Fighters[0]);
        }


        PendingHit DetectStrike(int a)
        {
            var result = new PendingHit();
            var attacker = state.Fighters[a];
            var defender = state.Fighters[1 - a];
            if (attacker.Action != FighterAction.Attack || attacker.MoveConnected) return result;
            var m = Def(attacker).GetMove(attacker.MoveId);
            if (m.Type == MoveType.Throw || m.Hitbox.IsEmpty || !m.IsActive(attacker.MoveFrame)) return result;
            if (!CanBeHitBy(defender, m.CanJuggle)) return result;

            Box hit = m.Hitbox.ToWorld(attacker.X, attacker.Y, attacker.Facing);
            Box contact;
            if (!TouchesHurtbox(defender, hit, out contact)) return result;

            result.Valid = true;
            result.Attacker = a;
            result.Params = HitParams.FromMove(m);
            result.AwayDirection = defender.X > attacker.X ? 1 : defender.X < attacker.X ? -1 : attacker.Facing;
            result.Parried = CanParry(defender, m.Guard);
            result.Blocked = !result.Parried && IsBlocking(defender, result.AwayDirection, m.Guard);
            result.HitX = contact.CenterX;
            result.HitY = contact.CenterY;

            return result;

        }

        void ProjectileConnected(int owner, PendingHit h)
        {
            var f = state.Fighters[owner];
            if (f.Action != FighterAction.Attack || f.MoveId != state.Projectiles[owner].MoveId) return;
            f.MoveConnected = true;
            f.MoveParried = h.Parried;
        }

        PendingHit DetectProjectileHit(int owner)
        {
            var result = new PendingHit();
            var p = state.Projectiles[owner];
            if (!p.Active) return result;
            var defender = state.Fighters[1 - owner];
            var pm = Def(state.Fighters[owner]).GetMove(p.MoveId);
            if (!CanBeHitBy(defender, pm.CanJuggle)) return result;
            var pd = pm.Projectile;
            Box hit = pd.Hitbox.ToWorld(p.X, p.Y, p.Facing);
            Box contact;
            if (!TouchesHurtbox(defender, hit, out contact)) return result;

            result.Valid = true;
            result.Attacker = owner;
            result.Params = HitParams.FromProjectileDef(pm);
            result.AwayDirection = p.Facing;
            result.Parried = CanParry(defender, pd.Guard);
            result.Blocked = !result.Parried && IsBlocking(defender, result.AwayDirection, pd.Guard);
            result.HitX = contact.CenterX;
            result.HitY = contact.CenterY;

            return result;
        }

        bool DetectThrow(int a)
        {
            var attacker = state.Fighters[a];
            var defender = state.Fighters[1 - a];
            if (attacker.Action != FighterAction.Attack || attacker.MoveConnected) return false;
            var m = Def(attacker).GetMove(attacker.MoveId);
            if (m.Type != MoveType.Throw || !m.IsActive(attacker.MoveFrame) || !IsThrowable(state, defender)) return false;
            if (m.ThrowRange > 0) return InFront(attacker, defender) && ThrowGap(attacker, defender) <= m.ThrowRange;
            Box grab = m.Hitbox.ToWorld(attacker.X, attacker.Y, attacker.Facing);
            return grab.Overlaps(BodyHurtbox(defender, Def(defender)).ToWorld(defender.X, defender.Y, defender.Facing));
        }

        int ThrowGap(Fighter attacker, Fighter defender)
        {
            Box a = Def(attacker).PushStand.ToWorld(attacker.X, attacker.Y, attacker.Facing);
            Box d = PushboxWorld(defender);
            int gap = a.X0 > d.X1 ? a.X0 - d.X1 : d.X0 > a.X1 ? d.X0 - a.X1 : 0;
            return gap;
        }

        bool KnockedOut(Fighter f)
        {
            if (f.Health > 0) return false;
            if (settings.Training) { f.Health = 1; return false; }
            f.Health = 0;
            f.IsKO = true;
            return true;
        }

        void Resolve(Fighter d, PendingHit h)
        {
            if (h.Parried) ApplyParry(d, h);
            else ApplyHit(d, h);
        }

        void ApplyParry(Fighter d, PendingHit h)
        {
            var s = state;
            d.ParrySerial++;
            d.LastParryX = h.HitX;
            d.LastParryY = h.HitY;
            AddMeter(d, SimConstants.ParryMeterGain);
            if (d.Airborne)
            {
                SetAction(d, FighterAction.Jump);
                d.AirAttackUsed = false;
            }
            else
            {
                bool low = d.ParryLow;
                ToIdle(d);
                d.Crouching = low;
                if (low) SetAction(d, FighterAction.Crouch);
            }
            if (s.Hitstop < SimConstants.ParryHitstop) s.Hitstop = SimConstants.ParryHitstop;
        }

        static bool CanParry(Fighter d, GuardType guard)
        {
            if (d.Action != FighterAction.Parry || d.ActionFrame > SimConstants.ParryWindowFrames) return false;
            if (guard == GuardType.Unblockable) return false;
            if (d.Airborne) return guard != GuardType.Low;
            return d.ParryLow ? guard == GuardType.Low || guard == GuardType.Mid : guard != GuardType.Low;
        }

        void ApplyHit(Fighter d, PendingHit h)
        {
            var s = state;
            var p = h.Params;
            var attacker = s.Fighters[h.Attacker];
            AddMeter(attacker, h.Blocked ? p.MeterOnBlock : p.MeterOnHit);
            AddMeter(d, p.MeterGain);
            d.HitSerial++;
            d.LastHitX = h.HitX;
            d.LastHitY = h.HitY;
            d.LastHitBlocked = h.Blocked;
            d.LastHitStrength = p.Strength;

            if (h.Blocked)
            {
                int chip = p.Chip;
                d.LastHitDamage = chip;
                d.Health -= chip;
                if (KnockedOut(d))
                {
                    Launch(d, h.AwayDirection, p.LaunchY);
                }
                else
                {
                    SetAction(d, FighterAction.Blockstun);
                    d.BlockstunRemaining = p.Blockstun;
                    d.HitstunRemaining = 0;
                    d.MoveId = -1;
                    d.MoveFrame = 0;
                    d.VelX = 0;
                    d.Crouching = Has(d.CurrentInput, InputBits.Down);
                    d.PushbackRemaining = h.AwayDirection * p.BlockPushback;
                    d.PushbackTransfers = !p.FromProjectile;
                }
            }
            else
            {
                bool inCombo = d.Action == FighterAction.Hitstun || d.Action == FighterAction.Launched;
                d.ComboCount = inCombo ? d.ComboCount + 1 : 1;
                int scale = 100 - SimConstants.ComboScaling * (d.ComboCount - 1);
                if (scale < SimConstants.ComboScalingMin) scale = SimConstants.ComboScalingMin;
                int damage = p.Damage * scale / 100;
                if (damage < 1 && p.Damage > 0) damage = 1;
                d.LastHitDamage = damage;
                d.ComboDamage = inCombo ? d.ComboDamage + damage : damage;
                d.Health -= damage;

                if (KnockedOut(d))
                {
                    Launch(d, h.AwayDirection, p.LaunchY);
                }
                else if (d.Airborne || p.Knockdown)
                {
                    Launch(d, h.AwayDirection, p.LaunchY);
                }
                else
                {
                    bool crouching = d.Crouching;
                    SetAction(d, FighterAction.Hitstun);
                    d.HitstunRemaining = p.Hitstun;
                    d.BlockstunRemaining = 0;
                    d.MoveId = -1;
                    d.MoveFrame = 0;
                    d.VelX = 0;
                    d.Crouching = crouching;
                    d.PushbackRemaining = h.AwayDirection * p.HitPushback;
                    d.PushbackTransfers = !p.FromProjectile;
                }
            }

            if (s.Hitstop < p.Hitstop) s.Hitstop = p.Hitstop;
        }

        static void Launch(Fighter d, int awayDirection, int launchVelY)
        {
            bool wasLaunched = d.Action == FighterAction.Launched;
            SetAction(d, FighterAction.Launched);
            d.Airborne = true;
            d.VelY = launchVelY > 0 ? launchVelY : SimConstants.DefaultLaunchVerticalVelocity;
            d.VelX = awayDirection * SimConstants.LaunchHorizontalVelocity;
            d.MoveId = -1;
            d.MoveFrame = 0;
            d.HitstunRemaining = 0;
            d.BlockstunRemaining = 0;
            d.PushbackRemaining = 0;
            d.Crouching = false;
            d.JuggleCount = wasLaunched ? d.JuggleCount + 1 : 1;
        }

        // Throws 

        void ConnectThrow(Fighter attacker, Fighter defender)
        {
            var m = Def(attacker).GetMove(attacker.MoveId);
            attacker.MoveConnected = true;
            attacker.GrabFrame = attacker.MoveFrame;
            // Prevents running grabs from pushing the attacker forward
            attacker.VelX = 0;
            SetAction(defender, FighterAction.BeingThrown);
            defender.MoveId = -1;
            defender.MoveFrame = 0;
            defender.VelX = 0;
            defender.VelY = 0;
            defender.HitstunRemaining = 0;
            defender.BlockstunRemaining = 0;
            defender.PushbackRemaining = 0;
            defender.Crouching = false;
            defender.PendingThrowDamage = m.Damage;
            defender.BufferedButtons = 0;
            defender.BufferTimer = 0;
        }

        void FinishThrow(Fighter defender, Fighter attacker)
        {
            int damage = state.Phase == MatchPhase.Fighting ? defender.PendingThrowDamage : 0;
            defender.PendingThrowDamage = 0;
            if (attacker.Action == FighterAction.Attack && attacker.MoveConnected)
            {
                var m = Def(attacker).GetMove(attacker.MoveId);
                AddMeter(attacker, m.MeterOnHit);
                AddMeter(defender, m.MeterGain);
            }
            int away = defender.X > attacker.X ? 1 : defender.X < attacker.X ? -1 : attacker.Facing;
            defender.HitSerial++;
            defender.LastHitX = defender.X;
            defender.LastHitY = defender.Y + 50 * SimConstants.SubPixelsPerPixel;
            defender.LastHitBlocked = false;
            defender.LastHitStrength = HitStrength.Throw;
            defender.LastHitDamage = damage;
            defender.ComboCount = 1;
            defender.ComboDamage = damage;
            defender.Health -= damage;
            KnockedOut(defender);
            Launch(defender, away, SimConstants.DefaultLaunchVerticalVelocity);
            if (state.Hitstop < 4) state.Hitstop = 4;
        }

        void ThrowTech(Fighter defender, Fighter attacker, bool bothThrew = false)
        {
            for (int i = 0; i < 2; i++)
            {
                var f = i == 0 ? defender : attacker;
                var o = i == 0 ? attacker : defender;
                SetAction(f, FighterAction.Blockstun);
                f.BlockstunRemaining = SimConstants.ThrowTechStun;
                f.HitstunRemaining = 0;
                f.MoveId = -1;
                f.MoveFrame = 0;
                f.MoveConnected = false;
                f.VelX = 0;
                f.Crouching = false;
                f.PendingThrowDamage = 0;
                f.BufferedButtons = 0;
                f.BufferTimer = 0;
                int away = f.X > o.X ? 1 : f.X < o.X ? -1 : -f.Facing;
                f.PushbackRemaining = away * SimConstants.ThrowTechPushback;
                f.PushbackTransfers = false;
            }
            MarkTech(defender, attacker);
            if (bothThrew) MarkTech(attacker, defender);
        }

        static void MarkTech(Fighter defender, Fighter attacker)
        {
            defender.HitSerial++;
            defender.LastHitX = defender.X + (attacker.X - defender.X) / 2;
            defender.LastHitY = 60 * SimConstants.SubPixelsPerPixel;
            defender.LastHitBlocked = true;
            defender.LastHitStrength = HitStrength.Throw;
            defender.LastHitDamage = 0;
        }

        bool IsCommandGrab(Fighter f) => f.Action == FighterAction.Attack && f.MoveId >= 0 && Def(f).GetMove(f.MoveId).CommandGrab;


        public static bool CanGrab(GameState s, int attacker) => IsThrowable(s, s.Fighters[1 - attacker]) && InFront(s.Fighters[attacker], s.Fighters[1 - attacker]);

        public static bool InFront(Fighter attacker, Fighter defender) => (defender.X - attacker.X) * attacker.Facing >= 0;

        static bool IsThrowable(GameState s, Fighter defender)
        {
            if (defender.Airborne || defender.Y > SimConstants.GroundY || defender.ThrowInvulnerable > 0) return false;
            switch (defender.Action)
            {
                case FighterAction.Idle:
                case FighterAction.WalkForward:
                case FighterAction.WalkBackward:
                case FighterAction.Crouch:
                case FighterAction.Landing:
                case FighterAction.Parry:
                    return true;
                case FighterAction.Attack:
                    if (IsInvulnerable(s, defender)) return false;
                    var m = Def(defender).GetMove(defender.MoveId);
                    if (m.Type != MoveType.Throw) return true;
                    return !defender.MoveConnected && (!m.CommandGrab || defender.MoveFrame > m.LastActiveFrame);
                default:
                    return false;
            }
        }


        //Hurtboxes 

        bool IsInvulnerable(Fighter f) => IsInvulnerable(state, f);

        static bool IsInvulnerable(GameState s, Fighter f)
        {
            switch (f.Action)
            {
                case FighterAction.Knockdown:
                case FighterAction.WakeUp:
                case FighterAction.KO:
                case FighterAction.BeingThrown:
                    return true;
                case FighterAction.Attack:
                    if (Def(f).GetMove(f.MoveId).IsInvulnerable(f.MoveFrame)) return true;
                    break;
            }
            var o = ReferenceEquals(f, s.Fighters[0]) ? s.Fighters[1] : s.Fighters[0];
            return o.Action == FighterAction.BeingThrown;
        }

        bool CanBeHitBy(Fighter defender, bool attackCanJuggle)
        {
            if (IsInvulnerable(defender)) return false;
            if (defender.Action == FighterAction.Launched) return attackCanJuggle && !defender.IsKO && defender.JuggleCount < SimConstants.MaxJuggleHits;
            return true;
        }

        bool TouchesHurtbox(Fighter defender, Box attack, out Box contact)
        {
            var c = Def(defender);
            Box body = BodyHurtbox(defender, c).ToWorld(defender.X, defender.Y, defender.Facing);
            if (attack.Overlaps(body))
            {
                contact = attack.Intersect(body);
                return true;
            }
            Box extra = ExtraHurtbox(defender, c);
            if (!extra.IsEmpty)
            {
                Box w = extra.ToWorld(defender.X, defender.Y, defender.Facing);
                if (attack.Overlaps(w))
                {
                    contact = attack.Intersect(w);
                    return true;
                }
            }
            contact = Box.Empty;
            return false;
        }

        static Box BodyHurtbox(Fighter f, CharacterDef c)
        {
            if (f.Action == FighterAction.Attack)
            {
                var m = c.GetMove(f.MoveId);
                if (!m.BodyBox.IsEmpty) return m.BodyBox;
            }
            if (f.Airborne || f.Action == FighterAction.Launched) return c.HurtAir;
            return f.Crouching ? c.HurtCrouch : c.HurtStand;
        }

        static Box ExtraHurtbox(Fighter f, CharacterDef c)
        {
            if (f.Action != FighterAction.Attack) return Box.Empty;
            var m = c.GetMove(f.MoveId);
            return f.MoveFrame > m.Startup ? m.ExtraHurtbox : Box.Empty;
        }

        static bool IsBlocking(Fighter defender, int awayDirection, GuardType guard)
        {
            if (guard == GuardType.Unblockable || defender.Airborne) return false;
            switch (defender.Action)
            {
                case FighterAction.Idle:
                case FighterAction.WalkForward:
                case FighterAction.WalkBackward:
                case FighterAction.Crouch:
                case FighterAction.Blockstun:
                    break;
                default:
                    return false;
            }
            ushort input = defender.CurrentInput;
            bool holdingBack = awayDirection > 0 ? Has(input, InputBits.Right) : Has(input, InputBits.Left);
            if (!holdingBack) return false;
            bool crouchBlock = Has(input, InputBits.Down);
            switch (guard)
            {
                case GuardType.Low: return crouchBlock;
                case GuardType.Overhead: return !crouchBlock;
                default: return true;
            }
        }

        void SpawnProjectiles(int owner)
        {
            var f = state.Fighters[owner];
            if (f.Action != FighterAction.Attack) return;
            var m = Def(f).GetMove(f.MoveId);
            if (m.Projectile == null || f.MoveFrame != m.SpawnFrame) return;
            var p = state.Projectiles[owner];
            if (p.Active && m.MeterCost == 0) return;
            p.Active = true;
            p.MoveId = f.MoveId;
            p.X = f.X + f.Facing * m.Projectile.SpawnOffsetX;
            p.Y = f.Y + m.Projectile.SpawnOffsetY;
            p.VelX = f.Facing * m.Projectile.SpeedX;
            if (p.VelX == 0) p.VelX = f.Facing;
            p.VelY = m.Projectile.SpeedY;
            p.Age = 0;
        }

        void UpdateProjectiles()
        {
            var s = state;
            for (int i = 0; i < 2; i++)
            {
                var p = s.Projectiles[i];
                if (!p.Active) continue;
                p.X += p.VelX;
                p.Y += p.VelY;
                p.Age++;
            }

            var p0 = s.Projectiles[0];
            var p1 = s.Projectiles[1];
            if (p0.Active && p1.Active && ProjectileBox(0).Overlaps(ProjectileBox(1)))
            {
                p0.Active = false;
                p1.Active = false;
                s.ClashSerial++;
                s.ClashX = p0.X + (p1.X - p0.X) / 2;
                s.ClashY = p0.Y + (p1.Y - p0.Y) / 2;
            }

            int lo = s.CameraX - SimConstants.CameraHalfWidth - SimConstants.ProjectileCullMargin;
            int hi = s.CameraX + SimConstants.CameraHalfWidth + SimConstants.ProjectileCullMargin;
            for (int i = 0; i < 2; i++)
            {
                var p = s.Projectiles[i];
                if (!p.Active) continue;
                var pd = Def(s.Fighters[i]).GetMove(p.MoveId).Projectile;
                if (p.X < lo || p.X > hi || p.Age > pd.MaxLifetime || p.Y + pd.Hitbox.Y1 <= SimConstants.GroundY) p.Active = false;
            }
        }

        Box ProjectileBox(int owner)
        {
            var p = state.Projectiles[owner];
            var pd = Def(state.Fighters[owner]).GetMove(p.MoveId).Projectile;
            return pd.Hitbox.ToWorld(p.X, p.Y, p.Facing);
        }

    }
}