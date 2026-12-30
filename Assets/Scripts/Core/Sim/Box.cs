//Box.cs 
// A box is either local where the x is relative to the fighter's center or World which is based on absolute subpixels

namespace DFIR.Core.Sim
{
    public readonly struct Box
    {
        public readonly int X0, Y0, X1, Y1;
        
        public Box(int x0, int y0, int x1, int y1)
        {
            X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; 
        }

        public static readonly Box Empty = new Box(0,0,0,0);

        public bool IsEmpty => X1 <= X0 || Y1 <= Y0;
        public int Width => X1 - X0;
        public int Height => Y1 - Y0; 
        public int CenterX => X0 + (X1-X0) / 2;
        public int CenterY => Y0 + (Y1-Y0) / 2; 

        // Local box to world box for an owner at (x,y) facing right (+1) or left (-1) 
        public Box ToWorld(int x, int y, int facing)
        {
            return facing >= 0 
                ? new Box(x + X0, y + Y0, x + X1, y + Y1)
                : new Box(x - X1, y + Y0, x - X0, y + Y1);
        } 

        public bool Overlaps(Box o)
        {
            return !IsEmpty && !o.IsEmpty && X0 < o.X1 && o.X0 < X1 && Y0 < o.Y1 && o.Y0 < Y1; 
        }
       
        public Box Intersect(Box o)
        {
            return new Box(X0 > o.X0 ? X0 : o.X0, Y0 > o.Y0 ? Y0 : o.Y0,
                           X1 < o.X1 ? X1 : o.X1, Y1 < o.Y1 ? Y1 : o.Y1);
        }
        public override string ToString() => "[" + X0 + "," + Y0 + ".." + X1 + "," + Y1 + "]";
    }

    // World space box for visual drawing 
    public struct SimBox
    {
        public BoxType Type; 
        // 0 = P1, 1 = P2
        public int Owner;
        public Box Box;
        public SimBox(BoxType type, int owner, Box box)
        {
            Type = type; Owner = owner; Box = box;
        }
    }
}