// MoveDef.cs
// Definition of a move in the game, including its properties and behavior
// A moves's first frame is MoveFrame 1
// Hitboxes are active on MoveFrame Startup + 1 
// Boxes are local

namespace DFIR.Core.Sim
{
    public sealed class MoveDef
    {
        public readonly string Name; 
        public readonly string MotionName; 
        public readonly MoveType Type;
        public readonly Stance Stance; 
        public readonly HitStrength Strength;

        public readonly int Startup;
        public readonly int Active;
        public readonly int Recovery;
        
        public readonly int Damage;
        // Damage dealt by the move on block
        public readonly int Chip;
        public readonly int Hitstun; 
        public readonly int Blockstun; 
        public readonly int Hitstop;
        public readonly int HitPushback; 
        public readonly int BlockPushback; 
        public readonly GuardType Guard; 
        public readonly Box Hitbox; 
        public readonly Box ExtraHurtbox; 
        public readonly Box BodyBox; 
        public readonly bool Knockdown; 
        public readonly bool CanJuggle; 
        public readonly int LaunchVelY; 
        public readonly int InvulnerableStart;
        public readonly int InvulnerableEnd;

        public readonly int StartVelX; 
        public readonly int StartVelY; 
        public readonly int LandingRecovery; 

        public readonly int MeterOnStart;
        public readonly int MeterOnHit; 
        public readonly int MeterOnBlock; 
        public readonly int MeterGain; 

        public readonly int MotionLevel; 
        public readonly int CancelLevel; 
        public readonly int CancelFrame; 
        
        public readonly int SpawnFrame; 
        public readonly ProjectileDef Projectile; 

        public readonly int ThrowRange; 
        public readonly bool CommandGrab;
        public readonly int GrabRecovery; 

        public int Total => Startup + Active + Recovery;
        public int FirstActiveFrame => Startup + 1;
        public int LastActiveFrame => Startup + Active;
        public int MeterCost => MeterOnStart < 0 ? -MeterOnStart : 0;
        public bool IsActive(int frame) => frame > Startup && frame <= Startup + Active;
        public bool IsInvulnerable(int frame) => InvulnerableStart > 0 && frame >= InvulnerableStart && frame <= InvulnerableEnd;

        public MoveDef(string name, string motionName, MoveType type, Stance stance, HitStrength strength,
                       int startup, int active, int recovery,
                       int damage = 0, int chip = 0, int hitstun = 0, int blockstun = 0, int hitstop = 0,
                       int hitPushback = 0, int blockPushback = 0, GuardType guard = GuardType.Mid,
                       Box hitbox = default, Box extraHurtbox = default, Box bodyBox = default,
                       bool knockdown = false, bool canJuggle = false, int launchVelY = 0,
                       int invulnerableStart = 0, int invulnerableEnd = 0,
                       int startVelX = 0, int startVelY = 0, int landingRecovery = 0,
                       int meterOnStart = 0, int meterOnHit = 0, int meterOnBlock = 0, int meterGain = 0,
                       int motionLevel = 10, int cancelLevel = -1, int cancelFrame = 0,
                       int spawnFrame = 0, ProjectileDef projectile = null, int throwRange = 0,
                       bool commandGrab = false, int grabRecovery = 0)
        {
            Name = name; MotionName = motionName; Type = type; Stance = stance; Strength = strength;
            Startup = startup; Active = active; Recovery = recovery;
            Damage = damage; Chip = chip; Hitstun = hitstun; Blockstun = blockstun; Hitstop = hitstop;
            HitPushback = hitPushback; BlockPushback = blockPushback; Guard = guard;
            Hitbox = hitbox; ExtraHurtbox = extraHurtbox; BodyBox = bodyBox;
            Knockdown = knockdown; CanJuggle = canJuggle; LaunchVelY = launchVelY;
            InvulnerableStart = invulnerableStart; InvulnerableEnd = invulnerableEnd;
            StartVelX = startVelX; StartVelY = startVelY; LandingRecovery = landingRecovery;
            MeterOnStart = meterOnStart; MeterOnHit = meterOnHit; MeterOnBlock = meterOnBlock; MeterGain = meterGain;
            MotionLevel = motionLevel; CancelLevel = cancelLevel; CancelFrame = cancelFrame;
            SpawnFrame = spawnFrame; Projectile = projectile; ThrowRange = throwRange;
            CommandGrab = commandGrab; GrabRecovery = grabRecovery;
        }
    }

    public sealed class ProjectileDef
    {
        public readonly int SpeedX;
        public readonly int SpeedY;
        public readonly int SpawnOffsetX; 
        public readonly int SpawnOffsetY; 
        public readonly Box Hitbox; 
        public readonly int MaxLifetime;
        public readonly int Damage, Chip, Hitstun, Blockstun, Hitstop, HitPushback, BlockPushback;
        public readonly GuardType Guard;
        public readonly bool Knockdown;
        public readonly int LaunchVelY;

        public ProjectileDef(int speedX, int spawnOffsetX, int spawnOffsetY, Box hitbox, int maxLifetime,
                             int damage, int chip, int hitstun, int blockstun, int hitstop, 
                             int hitPushback, int blockPushback, int speedY = 0,
                             GuardType guard = GuardType.Mid, bool knockdown = false, int launchVelY = 0)
        {
            SpeedX = speedX; SpeedY = speedY; SpawnOffsetX = spawnOffsetX; SpawnOffsetY = spawnOffsetY; Hitbox = hitbox; MaxLifetime = maxLifetime;
            Damage = damage; Chip = chip; Hitstun = hitstun; Blockstun = blockstun; Hitstop = hitstop; HitPushback = hitPushback; BlockPushback = blockPushback;
            Guard = guard; Knockdown = knockdown; LaunchVelY = launchVelY;
        }   
        
    }

    public sealed class SpecialDef
    {
        public readonly MotionType Motion; 
        public readonly AttackButton Button;  
        public readonly bool Air; 
        public readonly int MoveId; 

        public SpecialDef(MotionType motion, AttackButton button, bool air, int moveId)
        {
            Motion = motion; Button = button; Air = air; MoveId = moveId;
        }
    }

    public sealed class MotionAnimation
    {
        // The motion associated with this animation (STAND_D_DF_FA)
        public readonly string Motion; 
        // Animation folder associated with this motion
        public readonly string Folder; 
        public readonly int Frames; 
        public readonly int Startup; 
        public readonly int Active; 
        public readonly int EffectX, EffectY;

        public MotionAnimation(string motion, string folder, int frames, int startup = 0, int active = 0, int effectX = 0, int effectY = 0)
        {
            Motion = motion; Folder = folder; Frames = frames; Startup = startup; Active = active; 
            EffectX = effectX; EffectY = effectY;
        }
    }   
}