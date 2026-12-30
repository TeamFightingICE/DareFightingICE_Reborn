// ParryTests.cs
// SF3-style parry on the PARRY button: a ParryWindowFrames window after the tap, standing
// parries mid/high/overhead, DOWN+PARRY parries low/mid, works on projectiles, loses to throws,
// a whiffed parry is punishable, and a successful parry leaves the parrier free to punish.

using DFIR.Core.Sim;
using NUnit.Framework;
using static DFIR.Tests.SimTestUtil;

namespace DFIR.Tests
{
    public class ParryTests
    {
        static FightGame CloseGame(int distancePx = 100)
        {
            var g = NewGame();
            SkipToFighting(g);
            WalkP1Until(g, distancePx);
            return g;
        }

        /// <summary>P1 starts `attack`; P2 taps `parry` `lead` frames before the first active frame.</summary>
        static FightGame Attack(ushort attack, int moveId, ushort parry, int lead, int distancePx = 100)
        {
            var g = CloseGame(distancePx);
            int startup = Move(g, 0, moveId).Startup;
            int tapAt = startup + 1 - lead; // frame index (1 = the attack's first frame)
            for (int frame = 1; frame <= startup + 1; frame++)
            {
                ushort p1 = frame == 1 ? attack : (ushort)(attack & (Down | Left | Right));
                ushort p2 = frame == tapAt ? parry : (ushort)0;
                g.Step(p1, p2);
            }
            if (tapAt < 1) Assert.Fail("lead larger than startup");
            return g;
        }

        [Test]
        public void StandingParry_NegatesMid_FreezesAndFreesTheParrier()
        {
            var g = Attack(P, DFIMoves.StandA, Parry, 3);
            Assert.AreEqual(1, P2(g).ParrySerial, "parried");
            Assert.AreEqual(0, P2(g).HitSerial);
            Assert.AreEqual(SimConstants.MaxHealth, P2(g).Health);
            Assert.AreEqual(SimConstants.ParryHitstop, g.State.Hitstop);
            Assert.AreEqual(FighterAction.Idle, P2(g).Action, "free to act right after the freeze");
            Assert.IsTrue(P1(g).MoveParried);
            Assert.AreEqual(SimConstants.ParryMeterGain, P2(g).Meter);
        }

        [Test]
        public void Parry_ThenPunish()
        {
            var g = Attack(P, DFIMoves.StandA, Parry, 3);
            Run(g, SimConstants.ParryHitstop);
            g.Step(0, P); // P1 is still in its jab
            Assert.IsTrue(RunUntil(g, q => P1(q).HitSerial == 1, 10), "parrier punishes");
        }

        [Test]
        public void ParryWindow_Expires()
        {
            var g = CloseGame();
            g.Step(0, Parry); // tap long before anything comes
            Run(g, SimConstants.ParryWindowFrames + 1);
            g.Step(P, 0);
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, 10), "too early: gets hit");
            Assert.AreEqual(0, P2(g).ParrySerial);
        }

        [Test]
        public void WhiffedParry_HasRecovery()
        {
            var g = NewGame();
            SkipToFighting(g);
            g.Step(Parry, 0);
            Assert.AreEqual(FighterAction.Parry, P1(g).Action);
            Run(g, SimConstants.ParryWindowFrames + SimConstants.ParryWhiffRecovery - 2, Right);
            Assert.AreEqual(FighterAction.Parry, P1(g).Action, "can't walk out of a whiffed parry");
            Run(g, 3, Right);
            Assert.AreNotEqual(FighterAction.Parry, P1(g).Action);
        }

        [Test]
        public void StandingParry_LosesToLow_LowParryCatchesIt()
        {
            var g = Attack((ushort)(Down | K), DFIMoves.CrouchB, Parry, 2);
            RunUntil(g, q => P2(q).HitSerial == 1, 5);
            Assert.AreEqual(1, P2(g).HitSerial, "standing parry doesn't cover lows");
            Assert.AreEqual(0, P2(g).ParrySerial);

            var g2 = Attack((ushort)(Down | K), DFIMoves.CrouchB, (ushort)(Down | Parry), 2);
            Assert.AreEqual(1, P2(g2).ParrySerial, "low parry");
            Assert.AreEqual(0, P2(g2).HitSerial);
        }

        [Test]
        public void LowParry_LosesToOverhead()
        {
            var g = NewGame();
            SkipToFighting(g);
            g.Step(Down, 0);
            g.Step((ushort)(Down | Left), 0);
            g.Step((ushort)(Left | P), 0); // overhead flip kick
            var flip = Move(g, 0, DFIMoves.QcbA);
            RunUntil(g, q => P1(q).MoveFrame >= flip.Startup - 3, 40);
            g.Step(0, (ushort)(Down | Parry));
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1 || P2(q).ParrySerial == 1, 40));
            Assert.AreEqual(1, P2(g).HitSerial, "low parry doesn't cover overheads");
        }

        [Test]
        public void Parry_Projectile()
        {
            var g = NewGame();
            SkipToFighting(g);
            g.Step(Down, 0);
            g.Step((ushort)(Down | Right), 0);
            g.Step((ushort)(Right | K), 0);
            var proj = Move(g, 0, DFIMoves.QcfB).Projectile;
            // Tap parry when the fireball is a few frames away.
            Assert.IsTrue(RunUntil(g, q => q.State.Projectiles[0].Active &&
                                           P2(q).X - q.State.Projectiles[0].X < 70 * Px, 200));
            g.Step(0, Parry);
            Assert.IsTrue(RunUntil(g, q => !q.State.Projectiles[0].Active, 20));
            Assert.AreEqual(1, P2(g).ParrySerial);
            Assert.AreEqual(SimConstants.MaxHealth, P2(g).Health);
            Assert.Greater(proj.Damage, 0);
        }

        [Test]
        public void Parry_LosesToThrow()
        {
            var g = CloseGame(60);
            g.Step((ushort)(Left | P), Parry);
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 10), "parry can be thrown");
        }

        static int Abs(int v) => v < 0 ? -v : v;
    }
}
