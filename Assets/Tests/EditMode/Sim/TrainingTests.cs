// TrainingTests.cs
// Training mode (MatchSettings.Training): no timer or round end, full meters, no K.O., health back after a combo,
// ResetTraining puts both fighters back in the middle. Normal matches keep their settings bytes (format 2).

using DFIR.Core.Sim;
using NUnit.Framework;
using static DFIR.Tests.SimTestUtil;

namespace DFIR.Tests
{
    public class TrainingTests
    {
        static FightGame NewTraining(int startHealth = 0) =>
            FightGame.Create(new MatchSettings(1, Characters.Zen, Characters.Zen, startHealth, SimConstants.MaxMeter) { Training = true });

        [Test]
        public void StartsFighting_WithFullMeters()
        {
            var g = NewTraining();
            Assert.IsTrue(g.IsTraining);
            Assert.AreEqual(MatchPhase.Fighting, g.Phase);
            Assert.AreEqual(SimConstants.MaxMeter, P1(g).Meter);
            Assert.AreEqual(SimConstants.MaxMeter, P2(g).Meter);
        }

        [Test]
        public void NoTimer_NoRoundEnd()
        {
            var g = NewTraining();
            Run(g, SimConstants.RoundFrames + 600);
            Assert.AreEqual(MatchPhase.Fighting, g.Phase);
            Assert.AreEqual(SimConstants.RoundFrames, g.State.RoundTimer);
            Assert.IsFalse(g.IsFinished);
        }

        [Test]
        public void MeterStaysFull_AfterSuper()
        {
            var g = NewTraining();
            // Quarter circle forward + super, as in CombatTests.
            g.Step(Down, 0);
            g.Step((ushort)(Down | Right), 0);
            g.Step((ushort)(Right | S), 0);
            Assert.AreEqual(DFIMoves.Super, P1(g).MoveId, "super came out");
            Assert.AreEqual(SimConstants.MaxMeter, P1(g).Meter);
        }

        [Test]
        public void NoKo_AndHealthRefillsAfterCombo()
        {
            var g = NewTraining(startHealth: 5);   // one jab would K.O.
            WalkP1Until(g, 100);
            g.Step(P, 0);
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, 10), "jab connects");
            Assert.IsFalse(P2(g).IsKO);
            Assert.AreEqual(FighterAction.Hitstun, P2(g).Action, "a grounded hit stays grounded (no K.O. launch)");
            Assert.IsFalse(P2(g).Airborne);
            Assert.GreaterOrEqual(P2(g).Health, 1);
            Assert.AreEqual(MatchPhase.Fighting, g.Phase);
            Assert.IsTrue(RunUntil(g, q => P2(q).ComboCount == 0 && P2(q).HitstunRemaining == 0, 120), "combo ends");
            Run(g, 1);
            Assert.AreEqual(5, P2(g).Health);
        }

        /// <summary>Chip damage shows on the health bar until the blockstun ends (it used to refill the same frame).</summary>
        [Test]
        public void ChipDamage_ShowsUntilTheBlockstunEnds()
        {
            var g = NewTraining();
            int full = P2(g).Health;
            ushort crouchBack = (ushort)(Down | Right);   // P2 faces left
            g.Step(Down, crouchBack);
            g.Step((ushort)(Down | Right), crouchBack);
            g.Step((ushort)(Right | K), crouchBack);
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, 200, 0, crouchBack), "fireball reaches P2");
            Assert.IsTrue(P2(g).LastHitBlocked);
            Run(g, 1, 0, crouchBack);
            Assert.AreEqual(FighterAction.Blockstun, P2(g).Action);
            Assert.Less(P2(g).Health, full, "chip shows during blockstun");
            Assert.IsTrue(RunUntil(g, q => q.State.Fighters[1].Action != FighterAction.Blockstun, 60, 0, crouchBack));
            Run(g, 1, 0, crouchBack);
            Assert.AreEqual(full, P2(g).Health, "and refills after it");
        }

        [Test]
        public void ResetTraining_PutsBothInTheMiddle()
        {
            var g = NewTraining();
            WalkP1Until(g, 100);
            Assert.AreNotEqual(SimConstants.StageCenter - SimConstants.StartOffsetX, P1(g).X);
            g.ResetTraining();
            Assert.AreEqual(SimConstants.StageCenter - SimConstants.StartOffsetX, P1(g).X);
            Assert.AreEqual(SimConstants.StageCenter + SimConstants.StartOffsetX, P2(g).X);
            Assert.AreEqual(MatchPhase.Fighting, g.Phase);
            Assert.AreEqual(SimConstants.MaxMeter, P1(g).Meter);
        }

        /// <summary>A motion typed just before a reset must not come out as a special just after it.</summary>
        [Test]
        public void ResetTraining_ForgetsTheInputHistory()
        {
            var g = NewTraining();
            WalkP1Until(g, 100);
            bool walked = false;
            for (int k = 0; k < SimConstants.InputHistoryLength; k++) walked |= P1(g).InputAt(k) != 0;
            Assert.IsTrue(walked, "the walk is in the history");
            g.ResetTraining();
            for (int k = 0; k < SimConstants.InputHistoryLength; k++) Assert.AreEqual(0, P1(g).InputAt(k), "frame " + k);
        }

        [Test]
        public void ResetTraining_DoesNothingInANormalMatch()
        {
            var g = NewGame();
            SkipToFighting(g);
            WalkP1Until(g, 100);
            int x = P1(g).X;
            g.ResetTraining();
            Assert.AreEqual(x, P1(g).X);
        }

        [Test]
        public void Settings_RoundTrip_NormalBytesUnchanged()
        {
            var normal = new MatchSettings(7, Characters.Zen, Characters.Zen);
            Assert.AreEqual(21, normal.ToBytes().Length);
            Assert.AreEqual(2, normal.ToBytes()[0]);
            var t = new MatchSettings(7, Characters.Zen, Characters.Zen) { Training = true };
            var back = MatchSettings.FromBytes(t.ToBytes());
            Assert.IsTrue(back.Training);
            Assert.AreEqual(t, back);
            Assert.IsFalse(MatchSettings.FromBytes(normal.ToBytes()).Training);
        }
    }
}
