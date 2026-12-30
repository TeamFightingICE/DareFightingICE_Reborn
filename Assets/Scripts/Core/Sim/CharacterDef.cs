// CharacterDef.cs 
// Description of a character including movement numbers, body boxes, and the move table 
// Shows how buttons pick moves 

using System; 
using System.Collections.Generic; 

namespace DFIR.Core.Sim
{
    public sealed class CharacterDef
    {
        // Standing, Crouching, Air * Punch Kick * Direction 
        public const int NormalSlots = 3 * 2 * 5;

        public readonly int Id;
        public readonly string Name; 
        public readonly int WalkForwardSpeed; 
        public readonly int WalkBackSpeed; 
        public readonly int JumpVelY; 
        public readonly int JumpForwardVelY;
        public readonly int JumpVelX; 
        public readonly int Gravity; 
        public readonly int LandingFrames; 
        public readonly int KnockdownFrames; 
        public readonly int WakeUpFrames;

        //Local body boxes
        public readonly Box PushStand, PushCrouch, PushAir;
        public readonly Box HurtStand, HurtCrouch, HurtAir; 

        //Sprite Data 
        public readonly int GraphicWidth, GraphicHeight, BodyCenterX, FeetY; 

        readonly MoveDef[] moves; 
        readonly int[] normals; 
        readonly SpecialDef[] specials; 
        readonly MotionAnimation[] anims; 
        readonly Dictionary<string, MotionAnimation> animationsByMotion; 
        //Move table and Special Table
        public readonly IReadOnlyList<MoveDef> Moves;
        public readonly IReadOnlyList<SpecialDef> Specials; 
        public readonly IReadOnlyList<MotionAnimation> Animations;

        public CharacterDef(int id, string name,
                            int walkForwardSpeed, int walkBackSpeed, int jumpVelY, int jumpForwardVelY, int jumpVelX, int gravity, 
                            int landingFrames, int knockdownFrames, int wakeUpFrames, 
                            Box pushStand, Box pushCrouch, Box pushAir, Box hurtStand, Box hurtCrouch, Box hurtAir, 
                            int graphicWidth, int graphicHeight, int bodyCenterX, int feetY, 
                            MoveDef[] moves, int [] normals, SpecialDef[] specials, MotionAnimation[] animations)
        {
            if (normals == null || normals.Length != NormalSlots) throw new ArgumentException("normals must have " + NormalSlots + " slots");
            Id = id; Name = name; 
            WalkForwardSpeed = walkForwardSpeed; WalkBackSpeed = walkBackSpeed; 
            JumpVelY = jumpVelY; JumpForwardVelY = jumpForwardVelY; JumpVelX = jumpVelX; Gravity = gravity;
            LandingFrames = landingFrames; KnockdownFrames = knockdownFrames; WakeUpFrames = wakeUpFrames;
            PushStand = pushStand; PushCrouch = pushCrouch; PushAir = pushAir; 
            HurtStand = hurtStand; HurtCrouch = hurtCrouch; HurtAir = hurtAir;
            GraphicWidth = graphicWidth; GraphicHeight = graphicHeight; BodyCenterX = bodyCenterX; FeetY = feetY;
            this.moves = moves; 
            this.normals = normals; 
            this.specials = specials; 
            anims = animations;
            animationsByMotion = new Dictionary<string, MotionAnimation>(StringComparer.Ordinal);
            foreach (var anim in animations){ animationsByMotion[anim.Motion] = anim;}
            Moves = Array.AsReadOnly(moves);
            Specials = Array.AsReadOnly(specials);
            Animations = Array.AsReadOnly(animations);
        }

        public int MoveCount => moves.Length;

        public MoveDef GetMove(int moveId)
        {
            return moveId >= 0 && moveId < moves.Length ? moves[moveId] : null;
        }

        static int Slot(Stance stance, AttackButton button, NormalDirection direction) => (((int)stance * 2) + (int)button) * 5 + (int)direction;

        public static int[] EmptyNormals()
        {
            var t = new int[NormalSlots];
            for (int i = 0, n = t.Length; i < n; i++) t[i] = -1;
            return t;
        }

        public static void SetNormal(int[] table, Stance stance, AttackButton button, NormalDirection direction, int moveId)
        {
            table[Slot(stance, button, direction)] = moveId;
        }

        // Normal move for the given stance, button, and direction. Returns -1 if no normal move is defined. Falls back to neutral direction if necessary.
        public int NormalFor(Stance stance, AttackButton button, NormalDirection direction = NormalDirection.Neutral)
        {
            if (button != AttackButton.Punch && button != AttackButton.Kick) return -1;
            int id = normals[Slot(stance, button, direction)];
            return id >= 0 || direction == NormalDirection.Neutral ? id : normals[Slot(stance, button, NormalDirection.Neutral)];
        }
        
        // Tries to get the stance, button, and direction for the given normal move ID. Returns true if found, false otherwise.
        public bool TryGetNormalSlot(int moveId, out Stance stance, out AttackButton button, out NormalDirection direction)
        {
            for (int i = 0; i < normals.Length; i++)
            {
                if (normals[i] != moveId) continue;
                direction = (NormalDirection)(i % 5);
                button = (AttackButton)((i / 5) % 2);
                stance = (Stance)(i / 10);
                return true;
            }
            stance = Stance.Standing; button = AttackButton.Punch; direction = NormalDirection.Neutral;
            return false;
        }

        public SpecialDef SpecialFor(int moveId)
        {
            foreach (var special in specials) if (special.MoveId == moveId) return special;
            return null;
        }

        public MotionAnimation Animation(string motion)
        {
            return motion != null && animationsByMotion.TryGetValue(motion, out var anim) ? anim : null;
        }

        internal SpecialDef SpecialAt(int i) => specials[i];
        internal int SpecialCount => specials.Length;

    }
    

    public static class Characters
    {
        public const int Zen = 0, Garnet = 1, Lud = 2, Nez = 3; 

        static readonly CharacterDef[] all =
        {
            ZenData.Create(Zen),
            GarnetData.Create(Garnet),
            LudData.Create(Lud),
            NezData.Create(Nez)
        };

        public static int Count => all.Length;

        public static bool IsValid(int id) => id >= 0 && id < all.Length; 

        public static CharacterDef Get(int id)
        {
            if (!IsValid(id)) throw new ArgumentOutOfRangeException(nameof(id), "Unknown character ID");
            return all[id];
        }

    }
}