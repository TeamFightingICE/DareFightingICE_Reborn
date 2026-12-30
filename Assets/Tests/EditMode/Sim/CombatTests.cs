// CombatTests.cs
// Hits, blocking, guard types, direction normals, specials, projectiles, the super and meter,
// throws, cancels, knockdowns and pushback - with ZEN's DareFightingICE data (ZEN vs ZEN).

using DFIR.Core.Sim;
using NUnit.Framework;
using static DFIR.Tests.SimTestUtil;

namespace DFIR.Tests
{
    public class CombatTests
    {
        static FightGame CloseGame(int distancePx = 100, int startMeter = 0)
        {
            var g = NewGame(0, 1, startMeter);
            SkipToFighting(g);
            WalkP1Until(g, distancePx);
            return g;
        }

        /// <summary>Quarter circle forward for P1 (facing right), button on the last frame.</summary>
        static void Qcf(FightGame g, ushort button, ushort p2 = 0)
        {
            g.Step(Down, p2);
            g.Step((ushort)(Down | Right), p2);
            g.Step((ushort)(Right | button), p2);
        }

        // ---- Basic hits ---------------------------------------------------------------

        [Test]
        public void StandingPunch_Hits_DamageHitstunHitstopMeterAndSerial()
        {
            var g = CloseGame(100);
            var m = Move(g, 0, DFIMoves.StandA);
            g.Step(P, 0);
            Assert.AreEqual(DFIMoves.StandA, P1(g).MoveId);
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, 10), "jab connects");
            Assert.AreEqual(SimConstants.MaxHealth - m.Damage, P2(g).Health);
            Assert.AreEqual(FighterAction.Hitstun, P2(g).Action);
            Assert.AreEqual(m.Hitstop, g.State.Hitstop);
            Assert.IsFalse(P2(g).LastHitBlocked);
            Assert.AreEqual(m.MeterOnHit, P1(g).Meter, "attacker gains meter on hit");
            Assert.AreEqual(m.MeterGain, P2(g).Meter, "defender gains meter too (DFI GiveEnergy)");
        }

        [Test]
        public void StandingPunch_OneHitPerMove()
        {
            var g = CloseGame(100);
            g.Step(P, 0);
            Run(g, 30);
            Assert.AreEqual(1, P2(g).HitSerial);
        }

        [Test]
        public void StandingPunch_WhiffsWhenFar()
        {
            var g = NewGame();
            SkipToFighting(g);
            g.Step(P, 0);
            Run(g, 30);
            Assert.AreEqual(0, P2(g).HitSerial);
            Assert.AreEqual(SimConstants.MaxHealth, P2(g).Health);
        }

        [Test]
        public void HoldingBack_BlocksMid_AndBothGainMeter()
        {
            var g = CloseGame(100);
            var m = Move(g, 0, DFIMoves.StandA);
            g.Step(P, Right); // P2 faces left, so Right is back
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, 10, 0, Right));
            Assert.IsTrue(P2(g).LastHitBlocked);
            Assert.AreEqual(FighterAction.Blockstun, P2(g).Action);
            Assert.AreEqual(SimConstants.MaxHealth, P2(g).Health, "normals do no chip");
            Assert.AreEqual(m.MeterOnBlock, P1(g).Meter);
        }

        [Test]
        public void HoldingForward_DoesNotBlock()
        {
            var g = CloseGame(100);
            g.Step(P, Left);
            RunUntil(g, q => P2(q).HitSerial == 1, 10, 0, Left);
            Assert.IsFalse(P2(g).LastHitBlocked);
        }

        [Test]
        public void Low_HitsStandingBlock_ButNotCrouchBlock()
        {
            Assert.AreEqual(GuardType.Low, Move(NewGame(), 0, DFIMoves.CrouchB).Guard);
            var g = CloseGame(100);
            g.Step((ushort)(Down | K), Right);
            RunUntil(g, q => P2(q).HitSerial == 1, 10, Down, Right);
            Assert.IsFalse(P2(g).LastHitBlocked, "standing block loses to a low");

            var g2 = CloseGame(100);
            ushort crouchBack = (ushort)(Down | Right);
            g2.Step((ushort)(Down | K), crouchBack);
            RunUntil(g2, q => P2(q).HitSerial == 1, 10, Down, crouchBack);
            Assert.IsTrue(P2(g2).LastHitBlocked);
        }

        /// <summary>The back special (punch, Flip Kick) hops in and must be blocked standing.</summary>
        [Test]
        public void FlipKick_IsOverhead_BeatsCrouchBlock_StandBlockStopsIt()
        {
            foreach (bool crouch in new[] { true, false })
            {
                var g = NewGame();
                SkipToFighting(g);
                ushort guard = crouch ? (ushort)(Down | Right) : Right;
                g.Step(Down, guard);
                g.Step((ushort)(Down | Left), guard);
                g.Step((ushort)(Left | P), guard);
                Assert.AreEqual(DFIMoves.QcbA, P1(g).MoveId);
                // Hold the guard only as it comes down (holding back earlier walks out of its range).
                int startup = Move(g, 0, DFIMoves.QcbA).Startup;
                RunUntil(g, q => P1(q).MoveFrame >= startup - 1, 60, 0, (ushort)(guard & Down));
                Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, 10, 0, guard), "flip kick reaches the opponent");
                Assert.AreEqual(!crouch, P2(g).LastHitBlocked, crouch ? "crouch block loses" : "stand block holds");
            }
        }

        // ---- Direction normals ----------------------------------------------------------

        [Test]
        public void DirectionNormals_PickTheDFIVariants()
        {
            var g = NewGame();
            SkipToFighting(g);
            g.Step((ushort)(Right | P), 0);
            Assert.AreEqual(DFIMoves.StandFA, P1(g).MoveId, "forward + punch");

            g = NewGame();
            SkipToFighting(g);
            g.Step((ushort)(Down | Right | K), 0);
            Assert.AreEqual(DFIMoves.CrouchFB, P1(g).MoveId, "down-forward + kick");

            g = NewGame();
            SkipToFighting(g);
            g.Step((ushort)(Down | K), 0);
            Assert.AreEqual(DFIMoves.CrouchB, P1(g).MoveId, "down + kick");

            g = NewGame();
            SkipToFighting(g);
            g.Step((ushort)(Left | P), 0);
            Assert.AreEqual(DFIMoves.ThrowA, P1(g).MoveId, "back + punch is the throw");

            g = NewGame();
            SkipToFighting(g);
            Run(g, 3, Up);
            Assert.IsTrue(RunUntil(g, q => P1(q).Airborne, 10));
            Run(g, 5);
            g.Step((ushort)(Down | K), 0);
            Assert.AreEqual(DFIMoves.AirDB, P1(g).MoveId, "air down + kick");

            g = NewGame();
            SkipToFighting(g);
            Run(g, 3, Up);
            RunUntil(g, q => P1(q).Airborne, 10);
            Run(g, 5);
            g.Step((ushort)(Up | P), 0);
            Assert.AreEqual(DFIMoves.AirUA, P1(g).MoveId, "air up + punch");
        }

        [Test]
        public void SuperButtonAlone_DoesNothing()
        {
            var g = NewGame(0, 1, SimConstants.MaxMeter);
            SkipToFighting(g);
            g.Step(S, 0);
            Assert.AreNotEqual(FighterAction.Attack, P1(g).Action);
        }

        // ---- Specials / projectiles -----------------------------------------------------

        [Test]
        public void Fireball_MotionSpawnsProjectile_ThatHits()
        {
            var g = NewGame();
            SkipToFighting(g);
            Qcf(g, P);
            Assert.AreEqual(DFIMoves.QcfA, P1(g).MoveId);
            Assert.IsTrue(RunUntil(g, q => q.State.Projectiles[0].Active, 30), "projectile spawns");
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, 200), "projectile reaches P2");
            Assert.AreEqual(SimConstants.MaxHealth - Move(g, 0, DFIMoves.QcfA).Projectile.Damage, P2(g).Health);
        }

        [Test]
        public void KickFireball_IsFasterThanPunchFireball()
        {
            var g = NewGame();
            Assert.Greater(Move(g, 0, DFIMoves.QcfB).Projectile.SpeedX, Move(g, 0, DFIMoves.QcfA).Projectile.SpeedX);
        }

        [Test]
        public void Fireball_MotionIsRelativeToFacing()
        {
            var g = NewGame();
            SkipToFighting(g);
            g.Step(0, Down);
            g.Step(0, (ushort)(Down | Left));
            g.Step(0, (ushort)(Left | P));
            Assert.AreEqual(DFIMoves.QcfA, P2(g).MoveId, "P2 faces left: left is forward");
        }

        [Test]
        public void Fireball_Blocked_DealsChip()
        {
            var g = NewGame();
            SkipToFighting(g);
            ushort crouchBack = (ushort)(Down | Right); // standing back would walk away from the slow fireball
            Qcf(g, K, crouchBack);
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, 200, 0, crouchBack));
            Assert.IsTrue(P2(g).LastHitBlocked);
            Assert.AreEqual(SimConstants.MaxHealth - Move(g, 0, DFIMoves.QcfB).Projectile.Chip, P2(g).Health);
        }

        [Test]
        public void OnlyOneFireballPerPlayer()
        {
            var g = NewGame();
            SkipToFighting(g);
            Qcf(g, P);
            RunUntil(g, q => P1(q).Action == FighterAction.Idle, 100);
            Assert.IsTrue(g.State.Projectiles[0].Active, "first fireball still travelling (slow)");
            Qcf(g, P);
            Assert.AreNotEqual(DFIMoves.QcfA, P1(g).MoveId);
        }

        /// <summary>A downward air fireball disappears in the floor; it used to fly on underground and block the next fireball.</summary>
        [Test]
        public void DownwardAirFireball_EndsAtTheFloor_SoTheNextFireballComesOut()
        {
            var g = NewGame();
            SkipToFighting(g);
            Run(g, 3, Up);
            Assert.IsTrue(RunUntil(g, q => P1(q).Airborne, 10));
            Run(g, 34);        // late in the jump: the fireball starts low enough to reach the floor on screen
            Qcf(g, K, Right);  // P2 (facing left) walks away so the fireball misses
            Assert.AreEqual(DFIMoves.AirQcfB, P1(g).MoveId);
            Assert.Less(Move(g, 0, DFIMoves.AirQcfB).Projectile.SpeedY, 0, "this test needs a downward air fireball");
            Assert.IsTrue(RunUntil(g, q => q.State.Projectiles[0].Active, 30, 0, Right), "air fireball spawns");
            var pd = Move(g, 0, DFIMoves.AirQcfB).Projectile;
            Assert.IsTrue(RunUntil(g, q => !q.State.Projectiles[0].Active, pd.MaxLifetime, 0, Right), "it ends");
            Assert.AreEqual(0, P2(g).HitSerial, "it missed");
            int top = g.State.Projectiles[0].Y + pd.Hitbox.Y1;
            Assert.IsTrue(top <= SimConstants.GroundY && top > SimConstants.GroundY + pd.SpeedY, "...the frame it went under the floor");
            Assert.LessOrEqual(g.State.Projectiles[0].Age, pd.MaxLifetime - 10, "well before its lifetime ran out");
            Assert.IsTrue(RunUntil(g, q => P1(q).Action == FighterAction.Idle, 120, 0, Right), "back on the ground");
            Qcf(g, P, Right);
            Assert.AreEqual(DFIMoves.QcfA, P1(g).MoveId, "the next fireball comes out");
        }

        [Test]
        public void Fireballs_Clash()
        {
            var g = NewGame();
            SkipToFighting(g);
            g.Step(Down, Down);
            g.Step((ushort)(Down | Right), (ushort)(Down | Left));
            g.Step((ushort)(Right | K), (ushort)(Left | K));
            Assert.IsTrue(RunUntil(g, q => q.State.ClashSerial == 1, 200), "fireballs cancel out");
            Assert.IsFalse(g.State.Projectiles[0].Active);
            Assert.IsFalse(g.State.Projectiles[1].Active);
            Assert.AreEqual(0, P1(g).HitSerial + P2(g).HitSerial);
        }

        [Test]
        public void BackSpecial_RushesForward()
        {
            var g = NewGame();
            SkipToFighting(g);
            int x0 = P1(g).X;
            g.Step(Down, 0);
            g.Step((ushort)(Down | Left), 0);
            g.Step((ushort)(Left | K), Left); // P2 walks away so nothing stops the rush
            Run(g, 10);
            Assert.Greater(P1(g).X - x0, 80 * Px, "moves forward by itself");
        }

        [Test]
        public void HoppingMove_LeavesGround_AndKeepsPlayingAfterLanding()
        {
            var g = NewGame();
            SkipToFighting(g);
            g.Step((ushort)(Right | P), 0); // forward punch hops (DFI speedY -10)
            Assert.IsTrue(RunUntil(g, q => P1(q).Airborne, 5), "hops");
            Assert.IsTrue(RunUntil(g, q => !P1(q).Airborne, 60));
            Assert.AreEqual(FighterAction.Attack, P1(g).Action, "a grounded move is not cut short by landing");
            Assert.AreEqual(DFIMoves.StandFA, P1(g).MoveId);
        }

        // ---- Super / meter --------------------------------------------------------------

        [Test]
        public void Super_NeedsMeter()
        {
            var g = NewGame();
            SkipToFighting(g);
            Qcf(g, S);
            Assert.AreNotEqual(DFIMoves.Super, P1(g).MoveId, "no meter, no super");
        }

        [Test]
        public void Super_CostsMeter_AndHits()
        {
            var g = NewGame(0, 1, SimConstants.MaxMeter);
            SkipToFighting(g);
            var m = Move(g, 0, DFIMoves.Super);
            Assert.AreEqual(100, m.MeterCost, "a one-bar (level 1) super");
            Qcf(g, S);
            Assert.AreEqual(DFIMoves.Super, P1(g).MoveId);
            Assert.AreEqual(SimConstants.MaxMeter - m.MeterCost, P1(g).Meter);
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, 200), "super projectile connects");
            Assert.AreEqual(SimConstants.MaxHealth - m.Projectile.Damage, P2(g).Health);
        }

        [Test]
        public void Super_ReplacesFireballOnScreen()
        {
            var g = NewGame(0, 1, SimConstants.MaxMeter);
            SkipToFighting(g);
            Qcf(g, P);
            RunUntil(g, q => P1(q).Action == FighterAction.Idle, 100);
            Assert.IsTrue(g.State.Projectiles[0].Active);
            Qcf(g, S);
            Assert.AreEqual(DFIMoves.Super, P1(g).MoveId);
            Assert.IsTrue(RunUntil(g, q => q.State.Projectiles[0].MoveId == DFIMoves.Super, 30));
        }

        [Test]
        public void Meter_IsCappedAndResetsEachRound()
        {
            // Capped: a jab that hits at full meter stays at MaxMeter.
            var g = NewGame(0, 1, SimConstants.MaxMeter);
            SkipToFighting(g);
            WalkP1Until(g, 70);
            g.Step(P, 0);
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, 20), "the jab hits");
            Run(g, 10);
            Assert.AreEqual(SimConstants.MaxMeter, P1(g).Meter);

            // Reset: meter built in round 1 is gone in round 2 (both sides back to the start meter, 0).
            g = NewGame(1, 1, 0);   // 1 HP: the jab ends the round
            SkipToFighting(g);
            WalkP1Until(g, 70);
            g.Step(P, 0);
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, 20), "the jab hits");
            Assert.Greater(P1(g).Meter + P2(g).Meter, 0, "round 1 built meter");
            Assert.IsTrue(RunUntil(g, q => q.State.RoundIndex == 1 && q.State.Phase == MatchPhase.Fighting, 2000), "round 2 starts");
            Assert.AreEqual(0, P1(g).Meter);
            Assert.AreEqual(0, P2(g).Meter);
        }

        // ---- Throws ---------------------------------------------------------------------

        [Test]
        public void Throw_WhenClose_DamagesAndKnocksDown()
        {
            var g = CloseGame(60);
            g.Step((ushort)(Left | P), 0);
            Assert.AreEqual(DFIMoves.ThrowA, P1(g).MoveId);
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 10));
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.Knockdown, 120));
            Assert.AreEqual(SimConstants.MaxHealth - Move(g, 0, DFIMoves.ThrowA).Damage, P2(g).Health);
        }

        [Test]
        public void Throw_IgnoresBlocking()
        {
            var g = CloseGame(60);
            g.Step((ushort)(Left | P), Right);
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 10, 0, Right));
        }

        [Test]
        public void Throw_CanBeTeched()
        {
            var g = CloseGame(60);
            g.Step((ushort)(Left | P), 0);
            RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 10);
            g.Step(0, (ushort)(P | K));
            Run(g, 40);
            Assert.AreEqual(SimConstants.MaxHealth, P2(g).Health, "teched: no damage");
            Assert.Greater(Distance(g), 80 * Px, "tech pushes both apart");
        }

        [Test]
        public void Throw_TechedByTheAiKey_WhileStillHoldingTheGrabbedAttacksButton()
        {
            var g = CloseGame(60);
            g.Step((ushort)(Left | P), K);   // P2 starts a kick and keeps K held: its startup cleared the button buffer
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 10, 0, K), "grabbed during the kick's startup");
            for (int f = 0; f < 40; f++)
                g.Step(0, P2(g).Action == FighterAction.BeingThrown ? DFIR.Core.AI.ThrowTech.Key(P2(g)) : (ushort)0);
            Assert.AreEqual(SimConstants.MaxHealth, P2(g).Health, "release, then P+K: teched");
        }

        [Test]
        public void Throws_OnTheSameFrame_Tech()
        {
            var g = CloseGame(60);
            g.Step((ushort)(Left | P), (ushort)(Right | P));
            Assert.IsTrue(RunUntil(g, q => P1(q).Action == FighterAction.Blockstun && P2(q).Action == FighterAction.Blockstun, 10), "both recoil");
            Run(g, 40);
            Assert.AreEqual(SimConstants.MaxHealth, P1(g).Health);
            Assert.AreEqual(SimConstants.MaxHealth, P2(g).Health);
        }

        [Test]
        public void EarlierThrow_BeatsALaterOne()
        {
            var g = CloseGame(60);
            g.Step((ushort)(Left | P), 0);
            g.Step(0, 0);
            g.Step(0, (ushort)(Right | P));   // P2 throws two frames later, still inside P1's startup
            Assert.AreEqual(DFIMoves.ThrowA, P2(g).MoveId);
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 10), "P1's throw comes out first");
        }

        [Test]
        public void WhiffedThrow_CanBeThrowPunished()
        {
            // P1 backs off out of range and throws at the air; P2 walks in and throws P1 during the whiff recovery.
            var g = CloseGame(60);
            Run(g, 12, Left, 0);
            Run(g, 4);
            g.Step((ushort)(Left | P), 0);
            Assert.AreEqual(DFIMoves.ThrowA, P1(g).MoveId);
            Run(g, 6);
            Run(g, 8, 0, Left);
            Assert.AreNotEqual(FighterAction.BeingThrown, P2(g).Action, "P1's throw whiffed");
            Assert.AreEqual(FighterAction.Attack, P1(g).Action, "P1 still recovering");
            g.Step(0, (ushort)(Right | P));
            Assert.IsTrue(RunUntil(g, q => P1(q).Action == FighterAction.BeingThrown, 10), "whiff punished");
        }

        [Test]
        public void Throw_WhiffsWhenFar()
        {
            var g = NewGame();
            SkipToFighting(g);
            g.Step((ushort)(Left | P), 0);
            Assert.AreEqual(DFIMoves.ThrowA, P1(g).MoveId, "DFI: the throw is performed anyway");
            Run(g, 40);
            Assert.AreEqual(SimConstants.MaxHealth, P2(g).Health);
        }

        /// <summary>
        /// Street Fighter throw range: the same gap between the bodies for every pairing (the grappler a bit more),
        /// whatever the characters' sprite offsets. P1 walks until the gap is `gapPx`, then throws.
        /// </summary>
        [TestCase(Characters.Zen, Characters.Garnet)]
        [TestCase(Characters.Garnet, Characters.Zen)]
        [TestCase(Characters.Garnet, Characters.Nez)]
        [TestCase(Characters.Nez, Characters.Lud)]
        [TestCase(Characters.Lud, Characters.Garnet)]
        public void NormalThrowRange_IsAGapBetweenTheBodies(int thrower, int victim)
        {
            int reach = Characters.Get(thrower).GetMove(DFIMoves.ThrowA).ThrowRange;
            Assert.AreEqual(thrower == Characters.Lud ? 60 * Px : 40 * Px, reach);
            Assert.IsTrue(ThrowsAtGap(thrower, victim, reach / Px - 4), "connects just inside the range");
            Assert.IsFalse(ThrowsAtGap(thrower, victim, reach / Px + 8), "whiffs just outside it");
        }

        static bool ThrowsAtGap(int thrower, int victim, int gapPx)
        {
            var g = FightGame.Create(new MatchSettings(1, thrower, victim));
            SkipToFighting(g);
            int front = Characters.Get(thrower).PushStand.X1, back = Characters.Get(victim).PushStand.X1;   // the victim faces left (mirrored)
            WalkP1Until(g, (front + back) / Px + gapPx);
            Run(g, 6);
            g.Step((ushort)(Left | P), 0);
            return RunUntil(g, q => P2(q).Action == FighterAction.BeingThrown, 10);
        }

        // ---- Cancels, knockdown, pushback, buffering --------------------------------------

        [Test]
        public void StandingPunch_CancelsIntoSpecial_OnHitOnly()
        {
            var m = Move(NewGame(), 0, DFIMoves.StandA);
            foreach (bool hit in new[] { true, false })
            {
                var g = hit ? CloseGame(100) : NewGame();
                if (!hit) SkipToFighting(g);
                g.Step(P, 0);
                RunUntil(g, q => P1(q).MoveFrame >= m.CancelFrame - 3, 40);
                Qcf(g, P);
                if (hit)
                    Assert.IsTrue(RunUntil(g, q => P1(q).MoveId == DFIMoves.QcfA, m.Hitstop + 4), "cancelled on hit");
                else
                    Assert.AreEqual(DFIMoves.StandA, P1(g).MoveId, "no cancel on whiff");
            }
        }

        [Test]
        public void Sweep_KnocksDown()
        {
            var g = CloseGame(100);
            g.Step((ushort)(Down | Right | K), 0);
            Assert.AreEqual(DFIMoves.CrouchFB, P1(g).MoveId);
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.Knockdown, 80));
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.Idle, 200), "gets back up");
        }

        [Test]
        public void CornerPushback_TransfersToAttacker()
        {
            var g = NewGame();
            SkipToFighting(g);
            // Walk P2 back into the right corner, then P1 follows.
            Run(g, 400, Right, Right);
            int p1Before = P1(g).X;
            g.Step(P, 0);
            RunUntil(g, q => P2(q).HitSerial == 1, 10);
            Run(g, 20);
            Assert.Less(P1(g).X, p1Before, "attacker slides back when the defender is cornered");
        }

        [Test]
        public void WalkForwardThenQuarterCircle_IsFireballNotRisingSpecial()
        {
            var g = NewGame();
            SkipToFighting(g);
            Run(g, 5, Right);
            Qcf(g, P);
            Assert.AreEqual(DFIMoves.QcfA, P1(g).MoveId);
        }

        [Test]
        public void ButtonPressedDuringRecovery_IsBuffered()
        {
            var g = NewGame();
            SkipToFighting(g);
            var m = Move(g, 0, DFIMoves.StandA);
            g.Step(P, 0);
            Run(g, m.Total - 3);
            g.Step(K, 0);
            Assert.IsTrue(RunUntil(g, q => P1(q).MoveId == DFIMoves.StandB, 6));
        }
    }
}
