// ComboTests.cs
// ZEN's Street Fighter style combo routes (Tools/tuning/ZEN.json): a +4 jab links into a jab, normals cancel
// into the Shoryuken and the Shinku Fireball, and the Shoryuken hits a grounded opponent up close.
// A combo = the defender's ComboCount reaches 2 (the second hit landed while it was still in hitstun).

using DFIR.Core.Sim;
using NUnit.Framework;
using static DFIR.Tests.SimTestUtil;

namespace DFIR.Tests
{
    public class ComboTests
    {
        static readonly ushort[] Jab = { P };
        static readonly ushort[] StandingKick = { K };
        static readonly ushort[] ShoryukenPunch = { Right, Right, Down, Down, (ushort)(Down | Right | P) };
        static readonly ushort[] Fireball = { Down, (ushort)(Down | Right), (ushort)(Right | P) };
        static readonly ushort[] ShoryukenKick = { Right, Right, Down, Down, (ushort)(Down | Right | K) };
        static readonly ushort[] Shinku = { Down, Down, (ushort)(Down | Right), (ushort)(Down | Right), (ushort)(Right | S) };

        /// <summary>P1 (full meter, 70 px from P2) does `first`, then `second` with its button `delay` frames later, for every delay.</summary>
        static bool Combos(ushort[] first, ushort[] second)
        {
            for (int delay = 1; delay <= 40; delay++)
            {
                int start = first.Length - 1 + delay - (second.Length - 1);
                if (start < first.Length) continue;
                var g = NewGame(0, 1, SimConstants.MaxMeter);
                SkipToFighting(g);
                WalkP1Until(g, 70);
                var timeline = new ushort[start + second.Length + 120];
                first.CopyTo(timeline, 0);
                second.CopyTo(timeline, start);
                foreach (ushort input in timeline)
                {
                    g.Step(input, 0);
                    if (P2(g).ComboCount >= 2) return true;
                }
            }
            return false;
        }

        [Test]
        public void Jab_LinksIntoJab() => Assert.IsTrue(Combos(Jab, Jab));

        [Test]
        public void StandingKick_CancelsIntoShoryuken() => Assert.IsTrue(Combos(StandingKick, ShoryukenPunch));

        [Test]
        public void StandingKick_CancelsIntoShinkuFireball() => Assert.IsTrue(Combos(StandingKick, Shinku));

        /// <summary>A Fireball that hits up close can be cancelled into the Shinku Fireball (tuning: "cancel": "super").</summary>
        [Test]
        public void FireballThatHits_CancelsIntoShinkuFireball()
        {
            for (int delay = 1; delay <= 40; delay++)
            {
                var g = NewGame(0, 1, SimConstants.MaxMeter);
                SkipToFighting(g);
                WalkP1Until(g, 70);
                var timeline = new ushort[Fireball.Length + delay + Shinku.Length + 60];
                Fireball.CopyTo(timeline, 0);
                Shinku.CopyTo(timeline, Fireball.Length + delay);
                foreach (ushort input in timeline)
                {
                    bool inFireball = P1(g).Action == FighterAction.Attack && P1(g).MoveId == DFIMoves.QcfA;
                    g.Step(input, 0);
                    if (inFireball && P1(g).MoveId == DFIMoves.Super)
                    {
                        Assert.AreEqual(1, P2(g).HitSerial, "cancelled only after the fireball hit");
                        return;
                    }
                }
            }
            Assert.Fail("no delay cancels the Fireball into the Shinku Fireball");
        }

        /// <summary>
        /// The kick Shoryuken launches high; the Shinku Fireball (a projectile) cancelled from it must juggle. (The punch
        /// Shoryuken can't: it barely lifts, and the opponent lands before the super's projectile spawns.)
        /// </summary>
        [Test]
        public void ShoryukenKick_CancelsIntoShinkuFireball_ThatJugglesTheLaunchedOpponent()
        {
            for (int delay = 1; delay <= 40; delay++)
            {
                var g = NewGame(0, 1, SimConstants.MaxMeter);
                SkipToFighting(g);
                WalkP1Until(g, 70);
                var timeline = new ushort[ShoryukenKick.Length + delay + Shinku.Length + 120];
                ShoryukenKick.CopyTo(timeline, 0);
                Shinku.CopyTo(timeline, ShoryukenKick.Length + delay);
                foreach (ushort input in timeline)
                {
                    bool launched = P2(g).Action == FighterAction.Launched;
                    g.Step(input, 0);
                    if (launched && P2(g).HitSerial == 2 && g.State.Projectiles[0].MoveId == DFIMoves.Super) return;
                }
            }
            Assert.Fail("no delay lets the Shinku Fireball hit the launched opponent");
        }

        [TestCase(70)]
        [TestCase(110)]   // the fist also reaches forward, not only up
        public void Shoryuken_HitsAGroundedOpponentInFront(int distancePx)
        {
            var g = NewGame();
            SkipToFighting(g);
            WalkP1Until(g, distancePx);
            foreach (ushort input in ShoryukenPunch) g.Step(input, 0);
            Assert.AreEqual(DFIMoves.DpA, P1(g).MoveId);
            Assert.IsTrue(RunUntil(g, q => P2(q).HitSerial == 1, 20), "the rising fist hits a standing opponent");
        }

        [Test]
        public void ShinkuFireball_SpawnsInFront()
        {
            var super = Move(NewGame(), 0, DFIMoves.Super);
            Assert.Greater(super.Projectile.SpawnOffsetX, 0);
            Assert.AreEqual(0, super.StartVelX, "no backward slide");
        }
    }
}
