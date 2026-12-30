// PlayerInputSampler.cs

using DFIR.Core;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace DFIR.Game
{
    public sealed class PlayerInputSampler
    {
        const float StickDeadzone = 0.5f;

        readonly ushort[] latched = new ushort[2];
        readonly ushort[] suppressed = new ushort[2];
        const ushort Buttons = (ushort)(InputBits.Punch | InputBits.Kick | InputBits.Super | InputBits.Parry);

        public readonly ControlDevice[] Devices = { ControlDevice.KeyboardWasd, ControlDevice.KeyboardArrow };

        public bool NetplayMode;
        public int NetplayLocalPlayer;

        public void Update()
        {
            latched[0] = InputUtil.Latch(latched[0], Read(0));
            latched[1] = InputUtil.Latch(latched[1], Read(1));
        }

        public void SuppressHeld()
        {
            ClearLatched();
            suppressed[0] = (ushort)(ReadRaw(0) & Buttons);
            suppressed[1] = (ushort)(ReadRaw(1) & Buttons);
        }

        ushort Read(int player) => InputUtil.Unsuppressed(ReadRaw(player), ref suppressed[player]);

        public ushort Sample(int player)
        {
            ushort bits = InputUtil.Latch(latched[player], Read(player));
            return InputUtil.SOCDClean(bits);
        }

        public void ClearLatched()
        {
            latched[0] = 0;
            latched[1] = 0;
        }

        ushort ReadRaw(int player)
        {
            ushort bits = 0;
            if (NetplayMode)
            {
                if (player != NetplayLocalPlayer) return 0;
                bits |= ReadKeyboard(0);
                var pads = Gamepad.all;
                for (int i = 0; i < pads.Count; i++) bits |= ReadPad(pads[i]);
                return bits;
            }

            switch (Devices[player])
            {
                case ControlDevice.KeyboardWasd:
                    return ReadKeyboard(0);
                case ControlDevice.KeyboardArrow:
                    return ReadKeyboard(1);
                case ControlDevice.Gamepad1:
                    return ReadPad(PadFor(0));
                default:
                    return ReadPad(PadFor(1));
            }
        }

        static bool Down(ButtonControl c) => c.isPressed || c.wasPressedThisFrame;

        readonly Gamepad[] boundPads = new Gamepad[2];

        Gamepad PadFor(int k)
        {
            var mine = boundPads[k];
            if (mine != null && mine.added) return mine;
            var other = boundPads[1 - k];
            int skip = other == null || !other.added ? k : 0;
            var pads = Gamepad.all;
            for (int i = 0; i < pads.Count; i++)
            {
                if (pads[i] == other) continue;
                if (skip-- > 0) continue;
                return boundPads[k] = pads[i];
            }
            return null;
        }

        static ushort ReadKeyboard(int player)
        {
            var kb = Keyboard.current;
            if (kb == null) return 0;
            ushort b = 0;
            if (player == 0)
            {
                if (Down(kb.wKey)) b |= (ushort)InputBits.Up;
                if (Down(kb.sKey)) b |= (ushort)InputBits.Down;
                if (Down(kb.aKey)) b |= (ushort)InputBits.Left;
                if (Down(kb.dKey)) b |= (ushort)InputBits.Right;
                if (Down(kb.jKey)) b |= (ushort)InputBits.Punch;
                if (Down(kb.kKey)) b |= (ushort)InputBits.Kick;
                if (Down(kb.uKey)) b |= (ushort)InputBits.Super;
                if (Down(kb.iKey)) b |= (ushort)InputBits.Parry;
            }
            else
            {
                if (Down(kb.upArrowKey)) b |= (ushort)InputBits.Up;
                if (Down(kb.downArrowKey)) b |= (ushort)InputBits.Down;
                if (Down(kb.leftArrowKey)) b |= (ushort)InputBits.Left;
                if (Down(kb.rightArrowKey)) b |= (ushort)InputBits.Right;
                if (Down(kb.numpad1Key)) b |= (ushort)InputBits.Punch;
                if (Down(kb.numpad2Key)) b |= (ushort)InputBits.Kick;
                if (Down(kb.numpad4Key)) b |= (ushort)InputBits.Super;
                if (Down(kb.numpad5Key)) b |= (ushort)InputBits.Parry;
            }
            return b;
        }

        static ushort ReadPad(Gamepad pad)
        {
            if (pad == null) return 0;
            ushort b = 0;
            Vector2 stick = pad.leftStick.ReadValue();
            if (Down(pad.dpad.up) || stick.y > StickDeadzone) b |= (ushort)InputBits.Up;
            if (Down(pad.dpad.down) || stick.y < -StickDeadzone) b |= (ushort)InputBits.Down;
            if (Down(pad.dpad.left) || stick.x < -StickDeadzone) b |= (ushort)InputBits.Left;
            if (Down(pad.dpad.right) || stick.x > StickDeadzone) b |= (ushort)InputBits.Right;
            if (Down(pad.buttonWest)) b |= (ushort)InputBits.Punch;
            if (Down(pad.buttonSouth)) b |= (ushort)InputBits.Kick;
            if (Down(pad.buttonNorth)) b |= (ushort)InputBits.Super;
            if (Down(pad.buttonEast)) b |= (ushort)InputBits.Parry;
            return b;
        }
    }
}