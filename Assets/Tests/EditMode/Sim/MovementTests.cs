// MovementTests.cs
// Camera, stage corners, pushboxes, jumping and facing.

using System.Collections.Generic;
using DFIR.Core.Sim;
using NUnit.Framework;
using static DFIR.Tests.SimTestUtil;

namespace DFIR.Tests
{
    public class MovementTests
    {
        static void AssertInView(FightGame g)
        {
            var s = g.State;
            Assert.IsTrue(s.CameraX >= SimConstants.CameraMinX && s.CameraX <= SimConstants.CameraMaxX, "camera inside stage, frame " + g.Frame);
            for (int i = 0; i < 2; i++)
            {
                var f = s.Fighters[i];
                Assert.IsTrue(f.X >= SimConstants.EdgeMargin && f.X <= SimConstants.StageWidth - SimConstants.EdgeMargin, "fighter inside stage, frame " + g.Frame);
                int d = f.X - s.CameraX;
                if (d < 0) d = -d;
                Assert.IsTrue(d <= SimConstants.CameraHalfWidth - SimConstants.EdgeMargin, "fighter " + i + " in camera view, frame " + g.Frame);
            }
            int sep = s.Fighters[1].X - s.Fighters[0].X;
            if (sep < 0) sep = -sep;
            Assert.IsTrue(sep <= SimConstants.MaxFighterSeparation);
        }

        [Test]
        public void RandomMatch_CameraKeepsBothFightersInViewAndInsideStage()
        {
            var g = NewGame();
            var r1 = new RandomInputs(31); var r2 = new RandomInputs(47);
            int minCam = int.MaxValue, maxCam = int.MinValue;
            while (!g.IsFinished)
            {
                g.Step(r1.NextInput(), r2.NextInput());
                AssertInView(g);
                if (g.State.CameraX < minCam) minCam = g.State.CameraX;
                if (g.State.CameraX > maxCam) maxCam = g.State.CameraX;
            }
            Assert.IsTrue(maxCam > minCam, "camera should have scrolled");
        }

        [Test]
        public void WalkingBackAway_LimitedBySeparation_CameraScrollsToCorner()
        {
            var g = NewGame();
            SkipToFighting(g);
            for (int i = 0; i < 600; i++)
            {
                g.Step(Left, Right);
                AssertInView(g);
            }
            Assert.AreEqual(SimConstants.MaxFighterSeparation, Distance(g));
            Assert.AreEqual(SimConstants.StageCenter, g.State.CameraX, "symmetric retreat: camera stays");

            // Both now walk left: camera scrolls until the left stage edge (corner).
            for (int i = 0; i < 2000; i++)
            {
                g.Step(Left, Left);
                AssertInView(g);
            }
            Assert.AreEqual(SimConstants.CameraMinX, g.State.CameraX);
            Assert.AreEqual(SimConstants.EdgeMargin, P1(g).X, "P1 cornered at the stage edge");
        }

        [Test]
        public void WalkingIntoOpponent_PushesThem_NeverPassesThrough()
        {
            var g = NewGame();
            SkipToFighting(g);
            int p2Start = P2(g).X;
            for (int i = 0; i < 1500; i++)
            {
                g.Step(Right, 0);
                Assert.IsTrue(P1(g).X < P2(g).X, "P1 stays left of P2");
                Assert.IsTrue(Distance(g) >= 39 * Px, "pushboxes don't overlap: " + Distance(g));
                AssertInView(g);
            }
            Assert.IsTrue(P2(g).X > p2Start, "P2 got pushed");
            Assert.AreEqual(SimConstants.StageWidth - SimConstants.EdgeMargin, P2(g).X, "P2 pushed into the corner");
            Assert.AreEqual(SimConstants.CameraMaxX, g.State.CameraX);
        }

        [Test]
        public void BothWalkingIntoEachOther_DontPassThrough()
        {
            var g = NewGame();
            SkipToFighting(g);
            for (int i = 0; i < 400; i++)
            {
                g.Step(Right, Left);
                Assert.IsTrue(P1(g).X < P2(g).X);
                Assert.IsTrue(Distance(g) >= 39 * Px);
            }
        }

        [Test]
        public void Jump_LeavesGroundAndLands()
        {
            var g = NewGame();
            SkipToFighting(g);
            g.Step(Up, 0);
            Assert.AreEqual(FighterAction.Prejump, P1(g).Action);
            int maxY = 0, airFrames = 0;
            for (int i = 0; i < 80; i++)
            {
                g.Step(0, 0);
                if (P1(g).Airborne) airFrames++;
                if (P1(g).Y > maxY) maxY = P1(g).Y;
            }
            Assert.IsTrue(maxY > 100 * Px, "jump height " + maxY);
            Assert.IsTrue(airFrames > 30 && airFrames < 50, "air time " + airFrames);
            Assert.AreEqual(0, P1(g).Y);
            Assert.AreEqual(FighterAction.Idle, P1(g).Action);
        }

        [Test]
        public void CrossoverJump_SwitchesFacing()
        {
            var g = NewGame();
            SkipToFighting(g);
            WalkP1Until(g, 100);
            g.Step((ushort)(Up | Right), 0);
            Run(g, 60);
            Assert.IsTrue(P1(g).X > P2(g).X, "P1 jumped over P2");
            Assert.AreEqual(-1, P1(g).Facing);
            Assert.AreEqual(1, P2(g).Facing);
            Assert.IsTrue(-Distance(g) >= 39 * Px);

            // Forward is now left for P1: walking left approaches P2.
            int d = -Distance(g);
            g.Step(Right, 0);
            Run(g, 10, Left, 0);
            Assert.IsTrue(-Distance(g) < d);
        }

        [Test]
        public void FacingDoesNotSwitchMidJump()
        {
            var g = NewGame();
            SkipToFighting(g);
            WalkP1Until(g, 100);
            g.Step((ushort)(Up | Right), 0);
            for (int i = 0; i < 60; i++)
            {
                g.Step(0, 0);
                if (P1(g).Airborne) Assert.AreEqual(1, P1(g).Facing);
            }
        }

        [Test]
        public void CollectBoxes_ReturnsPushAndHurtboxes()
        {
            var g = NewGame();
            SkipToFighting(g);
            var boxes = new List<SimBox>();
            FightGame.CollectBoxes(g.State, 0, boxes);
            bool push = false, hurt = false;
            foreach (var b in boxes)
            {
                Assert.AreEqual(0, b.Owner);
                if (b.Type == BoxType.Push) push = true;
                if (b.Type == BoxType.Hurt) hurt = true;
                Assert.IsTrue(b.Box.X0 < P1(g).X && b.Box.X1 > P1(g).X);
            }
            Assert.IsTrue(push && hurt);

            // Active punch (startup 4) shows a hitbox in front of P1 on its 5th frame.
            g.Step(P, 0);
            Run(g, Move(g, 0, DFIMoves.StandA).Startup);
            boxes.Clear();
            FightGame.CollectBoxes(g.State, 0, boxes);
            bool hit = false;
            foreach (var b in boxes)
                if (b.Type == BoxType.Hit) { hit = true; Assert.IsTrue(b.Box.X0 > P1(g).X); }
            Assert.IsTrue(hit);
        }
    }
}
