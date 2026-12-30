// MatchFlowTests.cs
// Match rules: exactly 3 rounds always, 60 s timer, KO / double KO / timeout results.

using DFIR.Core.Sim;
using NUnit.Framework;
using static DFIR.Tests.SimTestUtil;

namespace DFIR.Tests
{
    public class MatchFlowTests
    {
        [Test]
        public void Constants_MatchSpec()
        {
            Assert.AreEqual(60, SimConstants.FramesPerSecond);
            Assert.AreEqual(3600, SimConstants.RoundFrames);
            Assert.AreEqual(3, SimConstants.RoundsPerMatch);
            Assert.AreEqual(100, SimConstants.SubPixelsPerPixel);
            Assert.AreEqual(192000, SimConstants.StageWidth, "two DareFightingICE screens");
            Assert.AreEqual(96000, SimConstants.CameraViewWidth, "one DareFightingICE screen wide");
            Assert.AreEqual(54000, SimConstants.CameraViewHeight);
            Assert.AreEqual(300, SimConstants.MaxMeter);
            Assert.AreEqual(400, SimConstants.MaxHealth);
        }

        [Test]
        public void InitialState_RoundOneIntro()
        {
            var g = NewGame();
            Assert.AreEqual(MatchPhase.RoundIntro, g.Phase);
            Assert.AreEqual(0, g.RoundIndex);
            Assert.AreEqual(60, g.RemainingSeconds);
            Assert.AreEqual(FightAnnouncement.RoundStart, g.Announcement);
            Assert.AreEqual(SimConstants.MaxHealth, P1(g).Health);
            Assert.AreEqual(SimConstants.MaxHealth, P2(g).Health);
            Assert.AreEqual(SimConstants.StageCenter, g.State.CameraX);
            Assert.AreEqual(1, P1(g).Facing);
            Assert.AreEqual(-1, P2(g).Facing);
            Assert.IsTrue(P1(g).X < P2(g).X);
            Assert.AreEqual(Outcome.None, g.MatchWinner);
        }

        [Test]
        public void NoInput_ExactlyThreeTimeoutDraws_ThenFinished()
        {
            var g = NewGame();
            int fightingFrames = 0;
            int[] perRound = new int[3];
            while (!g.IsFinished)
            {
                if (g.Phase == MatchPhase.Fighting) { fightingFrames++; perRound[g.RoundIndex]++; }
                g.Step(0, 0);
                Assert.IsTrue(g.Frame < 20000);
            }
            Assert.AreEqual(3 * SimConstants.RoundFrames, fightingFrames);
            for (int r = 0; r < 3; r++)
            {
                Assert.AreEqual(SimConstants.RoundFrames, perRound[r], "round " + r);
                Assert.AreEqual(Outcome.Draw, g.RoundWinner(r));
                Assert.AreEqual(RoundEndCause.Timeout, g.RoundCause(r));
            }
            Assert.AreEqual(0, g.RoundWins(0));
            Assert.AreEqual(0, g.RoundWins(1));
            Assert.AreEqual(Outcome.Draw, g.MatchWinner);
            int expectedFrames = 3 * (SimConstants.RoundIntroFrames + SimConstants.RoundFrames + SimConstants.RoundOutroFrames)
                                 + SimConstants.MatchOverFrames;
            Assert.AreEqual(expectedFrames, g.Frame);
            Assert.AreEqual(MatchPhase.Finished, g.Phase);

            // Stepping a finished game is harmless.
            g.Step(0, 0);
            Assert.IsTrue(g.IsFinished);
        }

        [Test]
        public void Timer_DisplaysCeilingSeconds()
        {
            var g = NewGame();
            SkipToFighting(g);
            Assert.AreEqual(3600, g.State.RoundTimer);
            Assert.AreEqual(60, g.RemainingSeconds);
            g.Step(0, 0);
            Assert.AreEqual(3599, g.State.RoundTimer);
            Assert.AreEqual(60, g.RemainingSeconds);
            Run(g, 59);
            Assert.AreEqual(3540, g.State.RoundTimer);
            Assert.AreEqual(59, g.RemainingSeconds);
            Run(g, 3539);
            Assert.AreEqual(1, g.State.RoundTimer);
            Assert.AreEqual(1, g.RemainingSeconds);
            Assert.AreEqual(MatchPhase.Fighting, g.Phase);
            g.Step(0, 0);
            Assert.AreEqual(0, g.RemainingSeconds);
            Assert.AreEqual(MatchPhase.RoundOver, g.Phase);
            Assert.AreEqual(FightAnnouncement.TimeOver, g.Announcement);
        }

        [Test]
        public void Timer_DoesNotRunDuringIntro()
        {
            var g = NewGame();
            Run(g, SimConstants.RoundIntroFrames - 1);
            Assert.AreEqual(MatchPhase.RoundIntro, g.Phase);
            Assert.AreEqual(SimConstants.RoundFrames, g.State.RoundTimer);
            g.Step(0, 0);
            Assert.AreEqual(MatchPhase.Fighting, g.Phase);
            Assert.AreEqual(SimConstants.RoundFrames, g.State.RoundTimer);
        }

        [Test]
        public void PlayersCannotActDuringIntro()
        {
            var g = NewGame();
            int x = P1(g).X;
            Run(g, 50, (ushort)(Right | P), Left);
            Assert.AreEqual(x, P1(g).X);
            Assert.AreEqual(FighterAction.Idle, P1(g).Action);
        }

        /// <summary>P1 walks in and jabs P2 (health 1) - KO.</summary>
        static void KoP2(FightGame g)
        {
            SkipToFighting(g);
            WalkP1Until(g, 80);
            g.Step(P, 0);
            Assert.IsTrue(RunUntil(g, x => x.Phase == MatchPhase.RoundOver, 60), "jab should KO");
        }

        [Test]
        public void KO_EndsRoundEarly_AndRoundThreeIsStillPlayedAfterTwoZero()
        {
            var g = NewGame(1);
            KoP2(g);
            Assert.AreEqual(Outcome.P1, g.RoundWinner(0));
            Assert.AreEqual(RoundEndCause.KO, g.RoundCause(0));
            Assert.IsTrue(g.State.RoundTimer > 3000, "KO ended the round early");
            Assert.IsTrue(P2(g).IsKO);

            // KO'd fighter falls and stays down; winner poses.
            RunUntil(g, x => x.Phase != MatchPhase.RoundOver, 400);
            Assert.AreEqual(MatchPhase.RoundIntro, g.Phase);
            Assert.AreEqual(1, g.RoundIndex);
            Assert.AreEqual(1, P2(g).Health, "health reset for the new round");
            Assert.IsFalse(P2(g).IsKO);
            Assert.AreEqual(SimConstants.StageCenter, g.State.CameraX);

            KoP2(g);
            Assert.AreEqual(2, g.RoundWins(0));
            RunUntil(g, x => x.Phase != MatchPhase.RoundOver, 400);

            // 2-0, but round 3 is still played.
            Assert.AreEqual(MatchPhase.RoundIntro, g.Phase);
            Assert.AreEqual(2, g.RoundIndex);
            Assert.AreEqual(Outcome.None, g.RoundWinner(2));
            SkipToFighting(g);
            RunUntil(g, x => x.Phase != MatchPhase.Fighting, 4000);
            Assert.AreEqual(Outcome.Draw, g.RoundWinner(2));
            Assert.AreEqual(RoundEndCause.Timeout, g.RoundCause(2));

            RunUntil(g, x => x.IsFinished, 1000);
            Assert.IsTrue(g.IsFinished);
            Assert.AreEqual(Outcome.P1, g.MatchWinner);
            Assert.AreEqual(2, g.RoundWins(0));
            Assert.AreEqual(0, g.RoundWins(1));
        }

        [Test]
        public void KO_WinnerPosesAndLoserStaysDown()
        {
            var g = NewGame(1);
            KoP2(g);
            Run(g, SimConstants.RoundOutroFrames - 5);
            Assert.AreEqual(MatchPhase.RoundOver, g.Phase);
            Assert.AreEqual(FighterAction.KO, P2(g).Action);
            Assert.AreEqual(FighterAction.Win, P1(g).Action);
        }

        [Test]
        public void DoubleKO_IsDraw()
        {
            var g = NewGame(1);
            SkipToFighting(g);
            int guard = 0;
            while (Distance(g) > 80 * Px && guard++ < 500) g.Step(Right, Left);
            Assert.AreEqual(P1(g).X - SimConstants.StageCenter, SimConstants.StageCenter - P2(g).X, "symmetric approach");
            g.Step(P, P);
            Assert.IsTrue(RunUntil(g, x => x.Phase == MatchPhase.RoundOver, 60));
            Assert.AreEqual(Outcome.Draw, g.RoundWinner(0));
            Assert.AreEqual(RoundEndCause.DoubleKO, g.RoundCause(0));
            Assert.AreEqual(0, g.RoundWins(0));
            Assert.AreEqual(0, g.RoundWins(1));
            Assert.AreEqual(FightAnnouncement.DoubleKO, g.Announcement);
        }

        [Test]
        public void Timeout_HigherHealthWins()
        {
            var g = NewGame();
            SkipToFighting(g);
            WalkP1Until(g, 80);
            g.Step(P, 0);
            Run(g, 30);
            Assert.IsTrue(P2(g).Health < P1(g).Health);
            RunUntil(g, x => x.Phase != MatchPhase.Fighting, 4000);
            Assert.AreEqual(Outcome.P1, g.RoundWinner(0));
            Assert.AreEqual(RoundEndCause.Timeout, g.RoundCause(0));
            Assert.AreEqual(1, g.RoundWins(0));

            // P2 wins round 2 the same way.
            SkipToFighting(g);
            int guard = 0;
            while (Distance(g) > 80 * Px && guard++ < 500) g.Step(0, Left);
            g.Step(0, 0);
            g.Step(0, P);
            Run(g, 30);
            RunUntil(g, x => x.Phase != MatchPhase.Fighting, 4000);
            Assert.AreEqual(Outcome.P2, g.RoundWinner(1));

            RunUntil(g, x => x.IsFinished, 6000);
            Assert.AreEqual(Outcome.Draw, g.RoundWinner(2));
            Assert.AreEqual(Outcome.Draw, g.MatchWinner, "1-1 with a drawn round = draw");
        }
    }
}
