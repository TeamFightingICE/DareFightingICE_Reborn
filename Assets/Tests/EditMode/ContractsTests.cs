using DFIR.Core;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class ContractsTests
    {
        [Test]
        public void Clean_LeftPlusRight_IsNeutral()
        {
            ushort raw = (ushort)(InputBits.Left | InputBits.Right | InputBits.Punch);
            Assert.AreEqual((ushort)InputBits.Punch, InputUtil.SOCDClean(raw));
        }

        [Test]
        public void Clean_UpPlusDown_IsUp()
        {
            ushort raw = (ushort)(InputBits.Up | InputBits.Down);
            Assert.AreEqual((ushort)InputBits.Up, InputUtil.SOCDClean(raw));
        }

        /// <summary>H-2: directions latched between two ticks must not merge into Left+Right (neutral) or Up+Down (a jump).</summary>
        [Test]
        public void Latch_KeepsTheNewestDirectionPerAxis_AndAddsButtons()
        {
            ushort L(InputBits a, InputBits b) => InputUtil.Latch((ushort)a, (ushort)b);
            Assert.AreEqual((ushort)InputBits.Right, L(InputBits.Left, InputBits.Right));
            Assert.AreEqual((ushort)InputBits.Down, L(InputBits.Up, InputBits.Down));
            Assert.AreEqual((ushort)(InputBits.Down | InputBits.Left), L(InputBits.Down, InputBits.Left), "other axis kept");
            Assert.AreEqual((ushort)InputBits.Left, L(InputBits.Left, InputBits.None), "a tap released before the tick still counts");
            Assert.AreEqual((ushort)(InputBits.Punch | InputBits.Kick | InputBits.Right),
                            L(InputBits.Punch | InputBits.Left, InputBits.Kick | InputBits.Right));
            Assert.AreEqual((ushort)(InputBits.Up | InputBits.Down), L(InputBits.None, InputBits.Up | InputBits.Down), "a live SOCD pair is left for Clean");
        }

        /// <summary>H-12: a button held through "RESUME" is ignored until released, then counts again.</summary>
        [Test]
        public void Unsuppressed_IgnoresAHeldButtonUntilItIsReleased()
        {
            const ushort p = (ushort)InputBits.Punch, k = (ushort)InputBits.Kick, right = (ushort)InputBits.Right;
            ushort suppressed = p;
            Assert.AreEqual(right, InputUtil.Unsuppressed((ushort)(p | right), ref suppressed), "still held: ignored");
            Assert.AreEqual(k, InputUtil.Unsuppressed(k, ref suppressed), "other buttons count");
            Assert.AreEqual(0, suppressed, "released");
            Assert.AreEqual(p, InputUtil.Unsuppressed(p, ref suppressed), "pressed again: counts");
        }

        /// <summary>M-GAME-1: a hit undone and redone by a rollback plays once; a real hit after the window still plays.</summary>
        [Test]
        public void EffectSerial_PlaysEachRealHitOnce()
        {
            var e = new EffectSerial();
            e.Reset(5);
            Assert.IsTrue(e.Fire(6, 100), "new hit");
            Assert.IsFalse(e.Fire(6, 101), "same serial: nothing new");
            Assert.IsFalse(e.Fire(5, 102), "rolled back: the predicted hit is undone");
            Assert.IsFalse(e.Fire(6, 103), "redone within the rollback window: the same hit, not shown again");
            Assert.IsFalse(e.Fire(5, 104));
            Assert.IsTrue(e.Fire(6, 120), "back up long after: a real hit");
            Assert.IsTrue(e.Fire(7, 121), "two quick hits both play");
            e.Reset(0);
            Assert.IsFalse(e.Fire(0, 0), "after a seek nothing plays until the serial goes up");
            Assert.IsTrue(e.Fire(1, 1));
        }
    }
}
