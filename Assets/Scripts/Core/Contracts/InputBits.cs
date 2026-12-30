// InputBits.cs 
// Player input bits for one frame. 
// 16 bits for ease of use with rollback and replays 
// Directional inputs are stored left and right, and the simulation converts them to forward and back based on the character's facing direction

using System; 

namespace DFIR.Core
{
    [Flags]
    public enum InputBits : ushort
    {
        None = 0,
        Up = 1 << 0,
        Down = 1 << 1,
        Left = 1 << 2,
        Right = 1 << 3,
        Punch = 1 << 4,
        Kick = 1 << 5,
        Super = 1 << 6,
        Parry = 1 << 7,
        Start = 1 << 8,
    }

    public static class InputUtil
    {
        // FightingGameGlossery Term : Simultaneous Opposite Cardinal Directions 
        // If both left and right are pressed, cancel both
        // If both up and down are pressed, up takes precedence
        // This is a common technique used in fighting games to prevent invalid inputs
        public static ushort SOCDClean(ushort raw)
        {
            var b = (InputBits)raw;
            if((b & (InputBits.Left | InputBits.Right)) == (InputBits.Left | InputBits.Right))
            {
                b &= ~(InputBits.Left | InputBits.Right);
            }
            if((b & (InputBits.Up | InputBits.Down)) == (InputBits.Up | InputBits.Down))
            {
                b &= ~(InputBits.Down);
            }
            return (ushort)b;
        }

        // Blocks buttons already held during a menu or pause transition until released 
        public static ushort Unsuppressed(ushort raw, ref ushort suppressed)
        {
            suppressed &= raw; 
            return (ushort)(raw & ~suppressed);
        }
        
        // Adds a newer input to the latched input 
        // If a direction is pressed, it will override the previous direction
        // Allows taps between 60 Hz ticks to survive without losing the latest direction
        public static ushort Latch(ushort latched, ushort newInput)
        {
            const ushort vertical = (ushort)(InputBits.Up | InputBits.Down);
            const ushort horizontal = (ushort)(InputBits.Left | InputBits.Right);
            ushort b = (ushort)(latched | newInput);
            if ((newInput & vertical) != 0) b = (ushort)((b & ~vertical) | (newInput & vertical));
            if ((newInput & horizontal) != 0) b = (ushort)((b & ~horizontal) | (newInput & horizontal));
            return b;
        }
    }
}