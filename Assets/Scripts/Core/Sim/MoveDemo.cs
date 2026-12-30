// MoveDemo.cs
// Per move input script and notation built from the character data

using System.Collections.Generic;
using System.Diagnostics;

namespace DFIR.Core.Sim
{
    public static class MoveDemo
    {
        const ushort Forward = (ushort)InputBits.Right;
        const ushort Backward = (ushort)InputBits.Left;
        const ushort Down = (ushort)InputBits.Down;
        const ushort Up = (ushort)InputBits.Up;

        public static ushort[] Build(CharacterDef def, int moveId)
        {
            var m = def.GetMove(moveId);
            var s = new List<ushort>();
            if (m == null) return s.ToArray();
            int tail = m.Total + (m.Projectile != null ? 70 : 40);

            var sp = def.SpecialFor(moveId);
            if (sp != null)
            {
                ushort button = ButtonBits(sp.Button);
                if (sp.Air) JumpUp(s, 10);
                else if (m.Type == MoveType.Throw && sp.Button != AttackButton.Super)
                {
                    Repeat(s, Forward, 80);
                    s.Add(0);
                }
                switch (sp.Motion)
                {
                    case MotionType.DP:
                        Repeat(s, Forward, 2);
                        Repeat(s, Down, 2);
                        s.Add((ushort)(Down | Forward | button));
                        break;
                    case MotionType.QCB:
                        Repeat(s, Down, 2);
                        Repeat(s, (ushort)(Down | Backward), 2);
                        s.Add((ushort)(Backward | button));
                        break;
                    default:
                        Repeat(s, Down, 2);
                        Repeat(s, (ushort)(Down | Forward), 2);
                        s.Add((ushort)(Forward | button));
                        break;
                }
                Repeat(s, 0, tail);
                return s.ToArray();
            }

            if (!def.TryGetNormalSlot(moveId, out Stance stance, out AttackButton btn, out NormalDirection direction)) return s.ToArray();
            ushort b = ButtonBits(btn);
            switch (stance)
            {
                case Stance.Crouching:
                    ushort hold = direction == NormalDirection.Forward ? (ushort)(Down | Forward) : Down;
                    Repeat(s, hold, 3);
                    s.Add((ushort)(hold | b));
                    Repeat(s, hold, m.Total + 4);
                    Repeat(s, 0, 30);
                    break;
                case Stance.Air:
                    JumpUp(s, 12);
                    ushort dir = direction == NormalDirection.Forward ? Forward : direction == NormalDirection.Up ? Up : direction == NormalDirection.Down ? Down : (ushort)0;
                    s.Add((ushort)(dir | b));
                    Repeat(s, dir, 3);
                    Repeat(s, 0, 70);
                    break;
                default:
                    if (direction == NormalDirection.Back)
                    {
                        Repeat(s, Forward, 80);
                        s.Add(0);
                        s.Add((ushort)(Backward | b));
                        Repeat(s, 0, 90);
                    }
                    else
                    {
                        ushort d = direction == NormalDirection.Forward ? Forward : (ushort)0;
                        Repeat(s, 0, 4);
                        s.Add((ushort)(d | b));
                        Repeat(s, 0, tail);
                    }
                    break;
            }

            return s.ToArray();

        }

        public static string InputText(CharacterDef def, int moveId)
        {
            var m = def.GetMove(moveId);
            if (m == null) return "";
            var sp = def.SpecialFor(moveId);
            if (sp != null)
            {
                string motion;
                switch (sp.Motion)
                {
                    case MotionType.DP: motion = "FORWARD, DOWN, DOWN-FORWARD"; break;
                    case MotionType.QCB: motion = "DOWN, DOWN-BACK, BACK"; break;
                    default: motion = "DOWN, DOWN-FORWARD, FORWARD"; break;
                }
                string text = (sp.Air ? "AIR: " : "") + motion + " + " + ButtonName(sp.Button);
                return m.MeterCost > 0 ? text + " (" + m.MeterCost + " METER)" : text;

            }
            if (!def.TryGetNormalSlot(moveId, out Stance stance, out AttackButton button, out NormalDirection direction)) return "";
            string b = ButtonName(button);
            switch (stance)
            {
                case Stance.Crouching:
                    return (direction == NormalDirection.Forward ? "DOWN-FORWARD + " : "DOWN + ") + b;
                case Stance.Air:
                    switch (direction)
                    {
                        case NormalDirection.Forward: return "AIR: FORWARD + " + b;
                        case NormalDirection.Up: return "AIR: UP + " + b;
                        case NormalDirection.Down: return "AIR: DOWN + " + b;
                        default: return "AIR: " + b;
                    }
                default:
                    switch (direction)
                    {
                        case NormalDirection.Forward: return "FORWARD + " + b;
                        case NormalDirection.Back: return "BACK + " + b + " (CLOSE)";
                        default: return b;
                    }
            }
        }

        public static string DisplayName(CharacterDef def, int moveId)
        {
            var m = def.GetMove(moveId);
            return m == null ? "" : m.Name.ToUpperInvariant();
        }

        public static string ButtonName(AttackButton button)
        {
            switch (button)
            {
                case AttackButton.Kick: return "KICK";
                case AttackButton.Super: return "SUPER";
                default: return "PUNCH";
            }
        }

        static ushort ButtonBits(AttackButton button)
        {
            switch (button)
            {
                case AttackButton.Kick: return (ushort)InputBits.Kick;
                case AttackButton.Super: return (ushort)InputBits.Super;
                default: return (ushort)InputBits.Punch;
            }
        }

        static void JumpUp(List<ushort> s, int riseFrames)
        {
            Repeat(s, Up, 3);
            Repeat(s, 0, 4 + riseFrames);
        }

        static void Repeat(List<ushort> s, ushort input, int frames)
        {
            for (int i = 0; i < frames; i++) s.Add(input);
        }

    }
}