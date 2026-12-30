// GrapplerTests.cs
// LUD as a Street Fighter style grappler (Tools/tuning/LUD.json): the Iron Piledriver command grab
// (QCB + Punch) and the Grand Slam Buster running grab super, against ZEN.

using DFIR.Core.Sim;
using NUnit.Framework;
using static DFIR.Tests.SimTestUtil;

namespace DFIR.Tests
{
    public class GrapplerTests
    {
        static CharacterDef Lud => Characters.Get(Characters.Lud);
        static CharacterDef Zen => Characters.Get(Characters.Zen);
        static MoveDef Piledriver => Lud.GetMove(DFIMoves.QcbA);

        static FightGame LudVsZen(int distancePx, int meter = 0)
        {
            var g = FightGame.Create(new MatchSettings(1, Characters.Lud, Characters.Zen, 0, meter));
            SkipToFighting(g);
            if (distancePx > 0) WalkP1Until(g, distancePx);
            Run(g, 6);   // settle
            return g;
        }

        /// <summary>P1 (facing right) inputs QCB + Punch; returns once the move has started.</summary>
        static void Qcb(FightGame g, ushort button, ushort p2 = 0)
        {
            g.Step(Down, p2);
            g.Step((ushort)(Down | Left), p2);
            g.Step((ushort)(Left | button), p2);
        }

        static bool Busy(Fighter f) => f.Action != FighterAction.Idle && f.Action != FighterAction.Crouch &&
                                       f.Action != FighterAction.WalkForward && f.Action != FighterAction.WalkBackward;

        [Test]
        public void Lud_IsAGrappler()
        {
            Assert.Less(Lud.WalkForwardSpeed, Characters.Get(Characters.Nez).WalkForwardSpeed, "slowest walk in the cast");
            var spd = Piledriver;
            Assert.AreEqual(MoveType.Throw, spd.Type);
            Assert.IsTrue(spd.CommandGrab);
            Assert.AreEqual(5, spd.FirstActiveFrame, "5 frame command grab");
            Assert.Greater(spd.Damage, Lud.GetMove(DFIMoves.ThrowB).Damage * 3 / 2, "much more damage than a normal throw");
            Assert.Greater(spd.ThrowRange, Lud.GetMove(DFIMoves.ThrowA).ThrowRange + 30 * Px, "far longer range than a normal throw");
            Assert.Greater(Lud.GetMove(DFIMoves.ThrowA).ThrowRange, Zen.GetMove(DFIMoves.ThrowA).ThrowRange, "grappler throw range");
            Assert.Greater(spd.Recovery, spd.GrabRecovery + 20, "far more punishable on whiff than on hit");
            Assert.AreEqual(MoveType.Throw, Lud.GetMove(DFIMoves.Super).Type, "the super is a grab too");
            Assert.AreEqual(GuardType.Overhead, Lud.GetMove(DFIMoves.DpA).Projectile.Guard, "Hammer Fist overhead for the mix-up");
            Assert.AreEqual(GuardType.Low, Lud.GetMove(DFIMoves.CrouchB).Guard, "low starter for the mix-up");
            Assert.Greater(Lud.GetMove(DFIMoves.DpB).InvulnerableEnd, 0, "invincible anti-air");
        }

        /// <summary>Every AIR_ move is an air move, whatever DareFightingICE's state column says (LUD's AIR_DB is CROUCH there).</summary>
        [Test]
        public void AirMoves_HaveTheAirStance_ForEveryCharacter()
        {
            for (int c = 0; c < Characters.Count; c++)
                for (int id = 0; id < Characters.Get(c).MoveCount; id++)
                {
                    var m = Characters.Get(c).GetMove(id);
                    if (m != null && m.MotionName.StartsWith("AIR_"))
                        Assert.AreEqual(Stance.Air, m.Stance, $"{Characters.Get(c).Name} {m.MotionName}");
                }
        }

        /// <summary>LUD.json tunes the Elbow Drop as a melee air normal; DFI's data gives it a speed, which made it a projectile.</summary>
        [Test]
        public void ElbowDrop_IsAMeleeAirNormal()
        {
            var m = Lud.GetMove(DFIMoves.AirDA);
            Assert.IsNull(m.Projectile);
            Assert.IsFalse(m.Hitbox.IsEmpty);
            Assert.AreEqual(10, m.Active);
        }

        /// <summary>The Body Splash ends when LUD lands, like every air move (it used to keep playing on the ground).</summary>
        [Test]
        public void BodySplash_EndsOnLanding()
        {
            var g = LudVsZen(0);
            Run(g, 3, Up);
            Assert.IsTrue(RunUntil(g, q => P1(q).Airborne, 10));
            Run(g, 5);
            g.Step((ushort)(Down | K), 0);
            Assert.AreEqual(DFIMoves.AirDB, P1(g).MoveId);
            Assert.IsTrue(RunUntil(g, q => !P1(q).Airborne, 120), "lands");
            Assert.AreNotEqual(FighterAction.Attack, P1(g).Action, "the splash stops on landing");
        }

        /// <summary>
        /// GARNET's Rising Strike is still in the air when its frames run out. It must stay in recovery until it lands,
        /// not turn into a jump that can attack or parry (which skipped its punish window).
        /// </summary>
        [Test]
        public void GroundedMoveStillInTheAir_StaysInRecoveryUntilItLands()
        {
            var g = FightGame.Create(new MatchSettings(1, Characters.Garnet, Characters.Zen));
            SkipToFighting(g);
            foreach (ushort input in new[] { Right, Right, Down, Down, (ushort)(Down | Right | K) }) g.Step(input, 0);
            Assert.AreEqual(DFIMoves.DpB, P1(g).MoveId);
            // No move in today's data is still airborne at its end (GARNET's DP was until its lift was tuned down):
            // give it more lift here, the rule under test is the engine's.
            P1(g).VelY += 1000;
            int total = Characters.Get(Characters.Garnet).GetMove(DFIMoves.DpB).Total;
            Assert.IsTrue(RunUntil(g, q => P1(q).MoveFrame >= total, 120), "the move runs out");
            Assert.IsTrue(P1(g).Airborne, "this test needs a move that is still in the air at its end");
            while (P1(g).Airborne)
            {
                g.Step(P, 0);   // mashing an air attack must do nothing
                Assert.AreEqual(FighterAction.Attack, P1(g).Action, "still in recovery");
                Assert.AreEqual(DFIMoves.DpB, P1(g).MoveId);
            }
            Run(g, 2);
            Assert.AreEqual(FighterAction.Idle, P1(g).Action, "free once it has landed");
        }

        [Test]
        public void IronPiledriver_GrabsFromLongRange_AndCantBeTeched()
        {
            var g = LudVsZen(150);
            Assert.Greater(Distance(g), 140 * Px, "out of normal throw range");
            Qcb(g, P);
            Assert.AreEqual(DFIMoves.QcbA, P1(g).MoveId);
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 10), "grabbed");
            Run(g, 6, 0, (ushort)(P | K));   // tech attempt
            Run(g, 60);
            Assert.AreEqual(SimConstants.MaxHealth - Piledriver.Damage, P2(g).Health, "command grabs can't be teched");
        }

        [Test]
        public void IronPiledriver_BeatsANormalThrow()
        {
            var g = LudVsZen(50);
            g.Step(Down, 0);
            g.Step((ushort)(Down | Left), 0);
            g.Step((ushort)(Left | P), (ushort)(Right | P));   // both grab on the same frame
            Assert.AreEqual(DFIMoves.QcbA, P1(g).MoveId);
            Assert.AreEqual(DFIMoves.ThrowA, P2(g).MoveId);
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 10), "the command grab wins");
            Assert.AreNotEqual(FighterAction.BeingThrown, P1(g).Action);
        }

        [Test]
        public void IronPiledriver_OnHit_LudRecoversFirst()
        {
            var g = LudVsZen(100);
            Qcb(g, P);
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 10));
            int p1Free = -1, p2Free = -1;
            for (int frame = 0; frame < 300 && (p1Free < 0 || p2Free < 0); frame++)
            {
                g.Step(0, 0);
                if (p1Free < 0 && !Busy(P1(g))) p1Free = frame;
                if (p2Free < 0 && !Busy(P2(g))) p2Free = frame;
            }
            Assert.Less(p1Free, Piledriver.Total - Piledriver.FirstActiveFrame, "connected: the short recovery, not the whiff one");
            Assert.Less(p1Free, p2Free, "LUD is free before the opponent gets up (okizeme)");
        }

        [Test]
        public void IronPiledriver_Whiff_IsPunishable()
        {
            var g = LudVsZen(0);   // round start: far away
            Assert.Greater(Distance(g), 160 * Px);
            Qcb(g, P);
            Assert.AreEqual(DFIMoves.QcbA, P1(g).MoveId);
            Run(g, Piledriver.Total - 2);
            Assert.AreEqual(DFIMoves.QcbA, P1(g).MoveId, "stuck in the whiff recovery");
            Assert.AreEqual(SimConstants.MaxHealth, P2(g).Health);
        }

        /// <summary>M-SIM-1: a whiffed command grab's recovery can be thrown (only its startup and active frames can't).</summary>
        [Test]
        public void IronPiledriver_WhiffRecovery_CanBeThrown()
        {
            var g = LudVsZen(0);   // far away: it whiffs
            Qcb(g, P);
            Assert.IsTrue(RunUntil(g, q => P1(q).MoveFrame > Piledriver.LastActiveFrame, 20));
            P2(g).X = P1(g).X + 60 * Px;   // walk-in distance, in front of LUD
            g.Step(0, (ushort)(Right | P));
            Assert.IsTrue(RunUntil(g, q => P1(q).Action == FighterAction.BeingThrown, 15), "thrown in the whiff recovery");
        }

        [Test]
        public void IronPiledriver_WhiffsOnAJump()
        {
            var g = LudVsZen(100);
            g.Step(0, Up);
            Run(g, 4, 0, Up);   // ZEN leaves the ground
            Qcb(g, P);
            Run(g, 10);
            Assert.AreNotEqual(FighterAction.BeingThrown, P2(g).Action);
        }

        /// <summary>
        /// Audit 4: QCF and QCB are mirror images. Each may start from the opposite diagonal (a rolled motion), and
        /// neither starts on its own diagonal. QCB (LUD's Iron Piledriver) used to need a plain down.
        /// </summary>
        [Test]
        public void QuarterCircles_AreEquallyLenient()
        {
            int MoveAfter(params ushort[] inputs)
            {
                var g = LudVsZen(100);   // LUD faces right: forward = Right
                foreach (var i in inputs) g.Step(i, 0);
                return P1(g).MoveId;
            }
            ushort dl = (ushort)(Down | Left), dr = (ushort)(Down | Right);
            Assert.AreEqual(DFIMoves.QcbA, MoveAfter(Down, dl, (ushort)(Left | P)), "QCB");
            Assert.AreEqual(DFIMoves.QcbA, MoveAfter(dr, dl, (ushort)(Left | P)), "QCB rolled in from down-forward");
            Assert.AreEqual(DFIMoves.QcfA, MoveAfter(Down, dr, (ushort)(Right | P)), "QCF");
            Assert.AreEqual(DFIMoves.QcfA, MoveAfter(dl, dr, (ushort)(Right | P)), "QCF rolled in from down-back");
            Assert.AreNotEqual(DFIMoves.QcbA, MoveAfter(dl, dl, (ushort)(Left | P)), "down-back, back is no QCB");
            Assert.AreNotEqual(DFIMoves.QcfA, MoveAfter(dr, dr, (ushort)(Right | P)), "down-forward, forward is no QCF");
        }

        /// <summary>H-7: a ranged grab only reaches in front; an opponent who crossed behind LUD during startup is safe.</summary>
        [Test]
        public void IronPiledriver_DoesntGrabBehindLud()
        {
            var g = LudVsZen(100);
            Qcb(g, P);
            Assert.AreEqual(1, P1(g).Facing);
            P2(g).X = P1(g).X - 60 * Px;   // crossed over: well inside the range, but behind
            Assert.IsFalse(FightGame.CanGrab(g.State, 0), "the public rule (RlTrainer) agrees");
            Run(g, 10);
            Assert.AreNotEqual(FighterAction.BeingThrown, P2(g).Action);
            Assert.AreEqual(SimConstants.MaxHealth, P2(g).Health);
        }

        /// <summary>Jump beats throw: a jump input on the grab's startup escapes it from the very first PreJump frame.</summary>
        [Test]
        public void IronPiledriver_WhiffsOnJumpStartup()
        {
            var g = LudVsZen(100);
            Qcb(g, P);
            g.Step(0, Up);
            Assert.AreEqual(FighterAction.Prejump, P2(g).Action);
            Assert.IsFalse(FightGame.CanGrab(g.State, 0), "the public rule (RlTrainer) agrees");
            Run(g, 10);
            Assert.AreNotEqual(FighterAction.BeingThrown, P2(g).Action);
            Assert.AreEqual(SimConstants.MaxHealth, P2(g).Health);
        }

        /// <summary>No throw can land in the first ThrowInvulnFrames frames after blockstun (same rule for hitstun and wake-up).</summary>
        [Test]
        public void IronPiledriver_CantGrabOnTheFirstFramesOutOfBlockstun()
        {
            bool grabbedLater = false;
            for (int stun = 1; stun <= 8; stun++)
            {
                var g = LudVsZen(100);
                Qcb(g, P);
                var d = P2(g);
                d.Action = FighterAction.Blockstun;
                d.ActionFrame = 0;
                d.BlockstunRemaining = stun;
                int free = -1, thrown = -1;
                for (int frame = 0; frame < 20 && thrown < 0; frame++)
                {
                    g.Step(0, 0);
                    if (free < 0 && P2(g).Action != FighterAction.Blockstun) free = frame;
                    if (P2(g).Action == FighterAction.BeingThrown) thrown = frame;
                }
                if (thrown < 0) continue;
                Assert.GreaterOrEqual(thrown, free + SimConstants.ThrowInvulnerableFrames, $"blockstun {stun}");
                grabbedLater = true;
            }
            Assert.IsTrue(grabbedLater, "a grab still lands once the protection is over");
        }

        [Test]
        public void IronPiledriver_BeatsBlocking()
        {
            var g = LudVsZen(100);
            Qcb(g, P, Right);   // ZEN holds back (guard)
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 10, 0, Right), "a grab can't be blocked");
        }

        [Test]
        public void NormalThrows_CanStillBeTeched()
        {
            var g = LudVsZen(70);
            g.Step((ushort)(Left | P), 0);
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 10));
            g.Step(0, (ushort)(P | K));
            Run(g, 40);
            Assert.AreEqual(SimConstants.MaxHealth, P2(g).Health);
        }

        [Test]
        public void GrandSlamBuster_RunsInAndGrabs()
        {
            var g = LudVsZen(220, SimConstants.MaxMeter);
            g.Step(Down, 0);
            g.Step((ushort)(Down | Right), 0);
            g.Step((ushort)(Right | S), 0);
            Assert.AreEqual(DFIMoves.Super, P1(g).MoveId);
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 40), "the run reaches and grabs");
            Run(g, 60);
            Assert.AreEqual(SimConstants.MaxHealth - Lud.GetMove(DFIMoves.Super).Damage, P2(g).Health);
        }

        [Test]
        public void GrandSlamBuster_ConnectingEarly_StopsTheRun_GivesMeter_AndRecoversGrabRecovery()
        {
            var g = LudVsZen(120, SimConstants.MaxMeter);
            P2(g).Meter = 0;   // room to see the meter the victim gains
            var spd = Lud.GetMove(DFIMoves.Super);
            g.Step(Down, 0);
            g.Step((ushort)(Down | Right), 0);
            g.Step((ushort)(Right | S), 0);
            Assert.AreEqual(DFIMoves.Super, P1(g).MoveId);
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 40), "grabbed");
            int connect = P1(g).MoveFrame;
            Assert.Less(connect, spd.LastActiveFrame - 10, "connected early in the active frames");
            int p1x = P1(g).X, p2x = P2(g).X, p1m = P1(g).Meter, p2m = P2(g).Meter;
            Run(g, SimConstants.ThrowFrames - 2);
            Assert.AreEqual(FighterAction.BeingThrown, P2(g).Action, "still held");
            Assert.AreEqual(p1x, P1(g).X, "LUD stops running once he has the opponent");
            Assert.AreEqual(p2x, P2(g).X, "the held opponent is not shoved across the stage");
            Assert.IsTrue(RunUntil(g, q => P2(q).Action != FighterAction.BeingThrown, 5), "hold ends");
            Assert.AreEqual(p1m + spd.MeterOnHit, P1(g).Meter, "the thrower gains meter on hit");
            Assert.AreEqual(p2m + spd.MeterGain, P2(g).Meter, "the victim gains meter too");
            int last = 0;
            for (int i = 0; i < 100 && P1(g).Action == FighterAction.Attack; i++) { last = P1(g).MoveFrame; g.Step(0, 0); }
            Assert.AreEqual(connect + SimConstants.ThrowFrames + spd.GrabRecovery, last,
                            "GrabRecovery frames after the hold, whenever the grab connected");
        }

        [Test]
        public void PalmBlast_CancelsAFireball()
        {
            var g = FightGame.Create(new MatchSettings(1, Characters.Lud, Characters.Zen, 0, 0));
            SkipToFighting(g);
            // ZEN (P2, facing left) throws a Hadoken.
            g.Step(0, Down);
            g.Step(0, (ushort)(Down | Left));
            g.Step(0, (ushort)(Left | P));
            Assert.IsTrue(RunUntil(g, q => q.State.Projectiles[1].Active, 30), "Hadoken out");
            Assert.IsTrue(RunUntil(g, q => q.State.Projectiles[1].X - P1(q).X < 170 * Px, 300));
            int clashes = g.State.ClashSerial;
            g.Step(Down, 0);
            g.Step((ushort)(Down | Right), 0);
            g.Step((ushort)(Right | P), 0);
            Assert.AreEqual(DFIMoves.QcfA, P1(g).MoveId);
            Run(g, 60);
            Assert.Greater(g.State.ClashSerial, clashes, "Palm Blast eats the fireball");
            Assert.AreEqual(SimConstants.MaxHealth, P1(g).Health);
        }
    }
}
