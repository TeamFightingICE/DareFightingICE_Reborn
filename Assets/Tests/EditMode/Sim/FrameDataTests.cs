// FrameDataTests.cs
// ZEN is tuned Street Fighter style (Tools/tuning/ZEN.json): frame advantage on hit / block is
// measured in the simulation (first free frame of the defender minus that of the attacker),
// the same way SF frame data counts it.

using DFIR.Core.Sim;
using NUnit.Framework;
using static DFIR.Tests.SimTestUtil;

namespace DFIR.Tests
{
    public class FrameDataTests
    {
        static bool Busy(Fighter f) =>
            f.Action == FighterAction.Attack || f.Action == FighterAction.Hitstun || f.Action == FighterAction.Blockstun;

        /// <summary>P1 does `attack` at close range; P2 holds `guard`. Returns the measured advantage.</summary>
        static int Advantage(ushort attack, int moveId, ushort guard, bool expectBlock)
        {
            var g = NewGame();
            SkipToFighting(g);
            WalkP1Until(g, 70);
            g.Step(attack, guard);
            Assert.AreEqual(moveId, P1(g).MoveId);
            var m = Move(g, 0, moveId);
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, m.Startup + 2, (ushort)(attack & Down), guard), "connects");
            Assert.AreEqual(m.FirstActiveFrame, P1(g).MoveFrame, "hits on the first active frame");
            Assert.AreEqual(expectBlock, P2(g).LastHitBlocked);

            int p1Free = -1, p2Free = -1;
            for (int frame = 0; frame < 200 && (p1Free < 0 || p2Free < 0); frame++)
            {
                g.Step(0, guard);
                if (g.State.Hitstop > 0) { frame--; continue; }
                if (p1Free < 0 && !Busy(P1(g))) p1Free = frame;
                if (p2Free < 0 && !Busy(P2(g))) p2Free = frame;
            }
            return p2Free - p1Free;
        }

        [TestCase(nameof(DFIMoves.StandA), P, 4, -1)]
        [TestCase(nameof(DFIMoves.StandB), K, 2, -3)]
        [TestCase(nameof(DFIMoves.CrouchA), Down | P, 4, -1)]
        [TestCase(nameof(DFIMoves.CrouchB), Down | K, 2, -2)]
        [TestCase(nameof(DFIMoves.StandFB), Right | K, 1, -6)]
        public void GroundNormal_HasStreetFighterAdvantage(string move, int attack, int onHit, int onBlock)
        {
            int id = (int)typeof(DFIMoves).GetField(move).GetValue(null);
            ushort block = (attack & Down) != 0 ? (ushort)(Down | Right) : Right;   // P2 faces left
            Assert.AreEqual(onHit, Advantage((ushort)attack, id, 0, false), "on hit");
            Assert.AreEqual(onBlock, Advantage((ushort)attack, id, block, true), "on block");
        }

        static bool Free(Fighter f) => f.Action == FighterAction.Idle || f.Action == FighterAction.Crouch ||
                                       f.Action == FighterAction.WalkForward || f.Action == FighterAction.WalkBackward;

        /// <summary>`character` (P1) inputs `inputs` at `distancePx` against ZEN holding `guard`; advantage as above,
        /// counting landing / knockdown as busy.</summary>
        static int Advantage(int character, ushort[] inputs, int distancePx, ushort guard, out bool knockdown)
        {
            var g = FightGame.Create(new MatchSettings(1, character, Characters.Zen, 0, 0));
            SkipToFighting(g);
            WalkP1Until(g, distancePx);
            Run(g, 6);
            foreach (var input in inputs) g.Step(input, guard);
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, 60, 0, guard), "connects");
            knockdown = false;
            int p1Free = -1, p2Free = -1;
            for (int frame = 0; frame < 300 && (p1Free < 0 || p2Free < 0); frame++)
            {
                g.Step(0, guard);
                if (g.State.Hitstop > 0) { frame--; continue; }
                knockdown |= P2(g).Action == FighterAction.Launched;
                if (p1Free < 0 && Free(P1(g))) p1Free = frame;
                if (p2Free < 0 && Free(P2(g))) p2Free = frame;
            }
            return p2Free - p1Free;
        }

        /// <summary>
        /// Every kick DP is as unsafe on block as its tuning says (blockstun - (active - 1 + recovery)). GARNET's used to
        /// stay airborne past its last frame and measured -36 for a tuned -32 (audit 2: its lift is now 23 px).
        /// </summary>
        [TestCase(Characters.Zen)]
        [TestCase(Characters.Garnet)]
        [TestCase(Characters.Lud)]
        [TestCase(Characters.Nez)]
        public void KickDp_OnBlock_MatchesItsTuning(int character)
        {
            var m = Characters.Get(character).GetMove(DFIMoves.DpB);
            ushort[] dp = { Right, Right, Down, Down, (ushort)(Down | Right | K) };
            Assert.AreEqual(m.Blockstun - (m.Active - 1 + m.Recovery), Advantage(character, dp, 40, Right, out _), m.Name);
        }

        static readonly ushort[] FlipKick = { Down, Down | Left, Left | P };

        [TestCase(Characters.Zen)]
        [TestCase(Characters.Nez)]
        public void FlipKick_HasItsTunedAdvantage_ThoughItLandsEarly(int character)
        {
            // Tuned +2 / -4 (ZEN.json, NEZ.json); it used to land-cancel into +9 / +3.
            Assert.AreEqual(2, Advantage(character, FlipKick, 100, 0, out bool kd), "on hit");
            Assert.IsFalse(kd);
            Assert.AreEqual(-4, Advantage(character, FlipKick, 100, Right, out _), "on block");
        }

        [Test]
        public void TunedMoves_KnockDownOnlyWhenTheTuningSaysSo()
        {
            // LUD's Rising Headbutt is tuned +2 on hit; DFI's DownProp used to make it a +52 knockdown.
            Assert.AreEqual(2, Advantage(Characters.Lud, new[] { (ushort)(Down | Right | P) }, 70, 0, out bool kd));
            Assert.IsFalse(kd, "Rising Headbutt");
            Assert.IsFalse(Characters.Get(Characters.Nez).GetMove(DFIMoves.QcfB).Projectile.Knockdown, "Sonic Wave (Kick), like ZEN's Hadoken (Kick)");
            Assert.IsFalse(Characters.Get(Characters.Lud).GetMove(DFIMoves.DpA).Projectile.Knockdown, "Hammer Fist");
            Assert.IsFalse(Characters.Get(Characters.Garnet).GetMove(DFIMoves.AirQcfB).Projectile.Knockdown, "Air Spark");
            Assert.IsTrue(Characters.Get(Characters.Zen).GetMove(DFIMoves.Super).Projectile.Knockdown, "the supers still do");
            Assert.IsTrue(Characters.Get(Characters.Zen).GetMove(DFIMoves.DpA).Knockdown, "and moves tuned to");
        }

        [Test]
        public void ShoryukenPunch_LaunchesTheOpponent()
        {
            // DFI's ImpactY -1 gave a 1 px/frame launch: the opponent never left the floor.
            var g = NewGame();
            SkipToFighting(g);
            WalkP1Until(g, 60);
            Run(g, 6);
            g.Step(Right, 0);
            g.Step(Down, 0);
            g.Step((ushort)(Down | Right | P), 0);
            Assert.AreEqual(DFIMoves.DpA, P1(g).MoveId);
            Assert.IsTrue(RunUntil(g, q => P2(q).Action == FighterAction.Launched, 10), "launched");
            int top = 0;
            for (int i = 0; i < 60 && P2(g).Action == FighterAction.Launched; i++) { g.Step(0, 0); if (P2(g).Y > top) top = P2(g).Y; }
            Assert.Greater(top, 20 * Px, "off the floor");
        }

        [Test]
        public void GarnetHopKick_EndsOnLanding()
        {
            // Tuned like an air move (no recovery): it used to stand frozen 41 frames after landing.
            var g = FightGame.Create(new MatchSettings(1, Characters.Garnet, Characters.Zen, 0, 0));
            SkipToFighting(g);
            g.Step(Right, 0);
            g.Step(Down, 0);
            g.Step((ushort)(Down | Right | P), 0);
            var hop = Characters.Get(Characters.Garnet).GetMove(DFIMoves.DpA);
            Assert.AreEqual(DFIMoves.DpA, P1(g).MoveId);
            int frames = 0;
            while (!Free(P1(g)) && frames < 200) { g.Step(0, 0); frames++; }
            Assert.Less(frames, hop.Total - 30, "free right after landing, not at the move's full length (" + hop.Total + ")");
        }

        [Test]
        public void Shoryuken_IsInvincibleOnStartup_AndUnsafeOnBlock()
        {
            var dp = Move(NewGame(), 0, DFIMoves.DpA);
            Assert.AreEqual(1, dp.InvulnerableStart);
            Assert.GreaterOrEqual(dp.InvulnerableEnd, dp.Startup + 1, "invincible through its first active frame");
            Assert.Less(dp.Blockstun - (dp.Active - 1 + dp.Recovery), -20, "big punish on block");
        }
    }
}
