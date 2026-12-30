// MotionInput.cs
// Defines the structure and handling of motion inputs for characters in the game
// Directions are read relative the character's facing direction


namespace DFIR.Core.Sim
{
    public static class MotionInput
    {
        // Max frames between the final input of a motion sequence and its recognition as valid
        public const int EndWindow = 8;
        // Max frames between the first and last input of a motion sequence to be considered valid
        public const int Window = 20;

        public static bool Matches(Fighter f, MotionType motion)
        {
            switch (motion)
            {
                case MotionType.QCF:
                    return Sequence(f, Direction.Forward, Direction.DownForward, Direction.Down);
                case MotionType.DP:
                    return Sequence(f, Direction.DownForward, Direction.Down, Direction.Forward, Direction.Forward);
                case MotionType.QCB:
                    return Sequence(f, Direction.Back, Direction.DownBack, Direction.DownNotBack);
                default:
                    return false;
            }
        }

        enum Direction { Forward, DownForward, Down, Back, DownBack, DownNotBack }

        //
        static bool Sequence(Fighter f, Direction last, Direction middle, Direction first)
        {
            int i = Find(f, last, 0, EndWindow);
            if (i < 0) return false;
            return Rest(f, i, middle, first);
        }

        // Checks if the input sequence matches the given directions in order, ensuring 'notAfter' does not occur before 'last'
        static bool Sequence(Fighter f, Direction last, Direction middle, Direction first, Direction notAfter)
        {
            int i = Find(f, last, 0, EndWindow);
            if (i < 0) return false;
            int n = Find(f, notAfter, 0, i - 1);
            if (n >= 0) return false;
            return Rest(f, i, middle, first);
        }

        static bool Rest(Fighter f, int i, Direction middle, Direction first)
        {
            int j = Find(f, middle, i + 1, Window);
            if (j < 0) return false;
            return Find(f, first, j + 1, Window) >= 0;
        }

        static int Find(Fighter f, Direction dir, int from, int to)
        {
            int max = to < SimConstants.InputHistoryLength - 1 ? to : SimConstants.InputHistoryLength - 1;
            for (int k = from; k <= max; k++)
            {
                if (Is(f.InputAt(k), f.Facing, dir)) return k;
            }
            return -1;
        }

        static bool Is(ushort input, int facing, Direction dir)
        {
            bool down = (input & (ushort)InputBits.Down) != 0;
            bool forward = FightGame.IsForward(input, facing);
            bool back = FightGame.IsBackward(input, facing);
            switch (dir)
            {
                case Direction.Forward: return forward && !down;
                case Direction.DownForward: return down && forward;
                case Direction.Back: return back && !down;
                case Direction.DownBack: return down && back;
                // Down or DownForward
                case Direction.DownNotBack: return down && !back;
                // Down or DownBack
                default: return down && !forward;
            }
        }
    }
}