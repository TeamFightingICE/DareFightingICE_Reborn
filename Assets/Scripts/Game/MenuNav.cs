// MenuNav.cs 

using UnityEngine;
using UnityEngine.InputSystem;

namespace DFIR.Game
{
    public sealed class MenuNav
    {
        const float InitialRepeatDelay = 0.4f;
        const float RepeatInterval = 0.12f;

        int heldDirection;
        float nextRepeatTime;

        public int ReadStep()
        {
            int dir = ReadVertical();
            int step = 0;
            if (dir != 0)
            {
                if (dir != heldDirection)
                {
                    step = -dir;
                    nextRepeatTime = Time.unscaledTime + InitialRepeatDelay;
                }
                else if (Time.unscaledTime >= nextRepeatTime)
                {
                    step = -dir;
                    nextRepeatTime = Time.unscaledTime + RepeatInterval;
                }
            }
            heldDirection = dir;
            return step;
        }

        int heldHorizontal;
        float nextHorizontalRepeat;

        public int ReadHorizontalStep()
        {
            int dir = ReadHorizontal();
            int step = 0;
            if (dir != 0)
            {
                if (dir != heldHorizontal)
                {
                    step = dir;
                    nextHorizontalRepeat = Time.unscaledTime + InitialRepeatDelay;
                }
                else if (Time.unscaledTime >= nextHorizontalRepeat)
                {
                    step = dir;
                    nextHorizontalRepeat = Time.unscaledTime + RepeatInterval;
                }
            }
            heldHorizontal = dir;
            return step;
        }

        public void Reset()
        {
            heldDirection = 0;
            heldHorizontal = 0;
        }

        static int ReadHorizontal()
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.leftArrowKey.isPressed || kb.aKey.isPressed) return -1;
                if (kb.rightArrowKey.isPressed || kb.dKey.isPressed) return 1;
            }
            var pads = Gamepad.all;
            for (int i = 0; i < pads.Count; i++)
            {
                float x = pads[i].leftStick.ReadValue().x;
                if (pads[i].dpad.left.isPressed || x < -0.5f) return -1;
                if (pads[i].dpad.right.isPressed || x > 0.5f) return 1;
            }
            return 0;
        }

        public static int ReadVertical()
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.upArrowKey.isPressed || kb.wKey.isPressed) return 1;
                if (kb.downArrowKey.isPressed || kb.sKey.isPressed) return -1;
            }
            var pads = Gamepad.all;
            for (int i = 0; i < pads.Count; i++)
            {
                float y = pads[i].leftStick.ReadValue().y;
                if (pads[i].dpad.up.isPressed || y > 0.5f) return 1;
                if (pads[i].dpad.down.isPressed || y < -0.5f) return -1;
            }
            return 0;
        }

        public static bool ConfirmPressed()
        {
            var kb = Keyboard.current;
            if (kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame ||
                               kb.spaceKey.wasPressedThisFrame || kb.jKey.wasPressedThisFrame)) return true;
            var pads = Gamepad.all;
            for (int i = 0; i < pads.Count; i++)
                if (pads[i].buttonSouth.wasPressedThisFrame) return true;
            return false;
        }

        public static bool BackPressed()
        {
            var kb = Keyboard.current;
            if (kb != null && (kb.escapeKey.wasPressedThisFrame || kb.backspaceKey.wasPressedThisFrame))
                return true;
            var pads = Gamepad.all;
            for (int i = 0; i < pads.Count; i++)
                if (pads[i].buttonEast.wasPressedThisFrame) return true;
            return false;
        }

        public static bool PausePressed()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.escapeKey.wasPressedThisFrame) return true;
            var pads = Gamepad.all;
            for (int i = 0; i < pads.Count; i++)
                if (pads[i].startButton.wasPressedThisFrame) return true;
            return false;
        }
    }
}