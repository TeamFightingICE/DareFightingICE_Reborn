// DfiCommandCenter.cs




using System.Collections.Generic;
using DFIR.Core.Sim;

namespace DFIR.Core.AI
{
    public enum DfiActionType : byte
    {
        Move,
        Movement,
        Parry,
    }

    public sealed class DfiAction
    {
        public readonly string Name;
        public readonly string Keys;
        public readonly bool Air;
        public readonly DfiActionType Type;
        internal readonly byte[] Directions;
        internal readonly ushort[] Buttons;

        public DfiAction(string name, string keys, bool air, DfiActionType type)
        {
            Name = name; Keys = keys; Air = air; Type = type;
            var dirs = new List<byte>();
            var buttons = new List<ushort>();
            string[] parts = keys.Split(' ');
            for (int i = 0; i < parts.Length; i++)
            {
                byte dir = 5;
                ushort button = 0;
                if (parts[i].Length == 1 && parts[i][0] >= '1' && parts[i][0] <= '9')
                {
                    dir = (byte)(parts[i][0] - '0');
                    if (i + 2 < parts.Length && parts[i + 1] == "_") i += 2;
                }
                button = ButtonOf(parts[i]);
                dirs.Add(dir);
                buttons.Add(button);
            }
            Directions = dirs.ToArray();
            Buttons = buttons.ToArray();
        }

        static ushort ButtonOf(string s)
        {
            switch (s)
            {
                case "A": return (ushort)InputBits.Punch;
                case "B": return (ushort)InputBits.Kick;
                case "C": return (ushort)InputBits.Super;
                case "P": return (ushort)InputBits.Parry;
                default: return 0;
            }
        }
        public override string ToString() => Name;
    }

    public static class DfiActions
    {
        static DfiAction M(string name, string keys, bool air = false) => new DfiAction(name, keys, air, DfiActionType.Move);
        static DfiAction W(string name, string keys) => new DfiAction(name, keys, false, DfiActionType.Movement);

        public static readonly DfiAction Super = M("STAND_D_DF_FC", "2 3 6 _ C");

        public static readonly DfiAction[] Ground =
        {
            M("STAND_D_DB_BA", "2 1 4 _ A"),
            W("FORWARD_WALK", "6"),
            W("JUMP", "8"), W("FOR_JUMP", "9"), W("BACK_JUMP", "7"),
            W("STAND_GUARD", "4"), W("CROUCH_GUARD", "1"),
            new DfiAction("PARRY", "P", false, DfiActionType.Parry),
            new DfiAction("CROUCH_PARRY", "2 _ P", false, DfiActionType.Parry),
            M("THROW_A", "4 _ A"), M("THROW_B", "4 _ B"),
            M("STAND_A", "A"), M("STAND_B", "B"), M("CROUCH_A", "2 _ A"), M("CROUCH_B", "2 _ B"),
            M("STAND_FA", "6 _ A"), M("STAND_FB", "6 _ B"), M("CROUCH_FA", "3 _ A"), M("CROUCH_FB", "3 _ B"),
            M("STAND_D_DF_FA", "2 3 6 _ A"), M("STAND_D_DF_FB", "2 3 6 _ B"),
            M("STAND_F_D_DFA", "6 2 3 _ A"), M("STAND_F_D_DFB", "6 2 3 _ B"),
            M("STAND_D_DB_BB", "2 1 4 _ B"),
        };

        public static readonly DfiAction[] Air =
        {
            new DfiAction("AIR_PARRY", "P", true, DfiActionType.Parry),
            M("AIR_A", "A", true), M("AIR_B", "B", true), M("AIR_DA", "2 _ A", true), M("AIR_DB", "2 _ B", true),
            M("AIR_FA", "6 _ A", true), M("AIR_FB", "6 _ B", true), M("AIR_UA", "8 _ A", true), M("AIR_UB", "8 _ B", true),
            M("AIR_D_DF_FA", "2 3 6 _ A", true), M("AIR_D_DF_FB", "2 3 6 _ B", true),
            M("AIR_F_D_DFA", "6 2 3 _ A", true), M("AIR_F_D_DFB", "6 2 3 _ B", true),
            M("AIR_D_DB_BA", "2 1 4 _ A", true), M("AIR_D_DB_BB", "2 1 4 _ B", true),
        };

        public static int MoveIdOf(CharacterDef def, DfiAction action)
        {
            if (action.Type != DfiActionType.Move) return -1;
            for (int id = 0; id < def.MoveCount; id++)
                if (def.GetMove(id).MotionName == action.Name) return id;
            return -1;
        }

        static readonly Dictionary<DfiAction, int>[] moveIds = BuildMoveIds();

        static Dictionary<DfiAction, int>[] BuildMoveIds()
        {
            var all = new List<DfiAction> { Super };
            all.AddRange(Ground);
            all.AddRange(Air);
            var table = new Dictionary<DfiAction, int>[Characters.Count];
            for (int c = 0; c < table.Length; c++)
            {
                table[c] = new Dictionary<DfiAction, int>();
                foreach (var a in all) table[c][a] = MoveIdOf(Characters.Get(c), a);
            }
            return table;
        }

        public static int MoveIdOf(int characterId, DfiAction action) =>
            moveIds[characterId].TryGetValue(action, out int id) ? id : -1;
    }

    public sealed class DfiCommandCenter
    {
        const int Capacity = 16;
        readonly ushort[] keys = new ushort[Capacity];
        int head, count;

        public bool GetSkillFlag() => count > 0;

        public void CommandCall(DfiAction action, int facing)
        {
            SkillCancel();
            for (int i = 0; i < action.Directions.Length && count < Capacity; i++)
                keys[(head + count++) % Capacity] = (ushort)(Absolute(action.Directions[i], facing) | action.Buttons[i]);
        }

        public ushort GetSkillKey()
        {
            if (count == 0) return 0;
            ushort k = keys[head];
            head = (head + 1) % Capacity;
            count--;
            return k;
        }

        public void SkillCancel()
        {
            head = 0;
            count = 0;
        }

        public static ushort Absolute(int numpad, int facing)
        {
            ushort forward = (ushort)(facing >= 0 ? InputBits.Right : InputBits.Left);
            ushort backward = (ushort)(facing >= 0 ? InputBits.Left : InputBits.Right);
            ushort up = (ushort)InputBits.Up, down = (ushort)InputBits.Down;
            switch (numpad)
            {
                case 1: return (ushort)(down | backward);
                case 2: return down;
                case 3: return (ushort)(down | forward);
                case 4: return backward;
                case 6: return forward;
                case 7: return (ushort)(up | backward);
                case 8: return up;
                case 9: return (ushort)(up | forward);
                default: return 0;
            }
        }
    }

}