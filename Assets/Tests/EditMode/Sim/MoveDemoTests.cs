// MoveDemoTests.cs
// Every move of every character: its move-list preview script really performs that move and
// it has input notation. Throw demos must actually grab the (hidden) dummy.

using DFIR.Core.Sim;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class MoveDemoTests
    {
        [Test]
        public void EveryDemo_PerformsItsMove()
        {
            for (int c = 0; c < Characters.Count; c++)
            {
                var def = Characters.Get(c);
                for (int id = 0; id < def.MoveCount; id++)
                {
                    var g = FightGame.Create(new MatchSettings(1, c, c, 0, SimConstants.MaxMeter));
                    SimTestUtil.SkipToFighting(g);
                    ushort[] script = MoveDemo.Build(def, id);
                    bool performed = false;
                    int hitsBefore = g.State.Fighters[1].HitSerial;
                    foreach (ushort input in script)
                    {
                        g.Step(input, 0);
                        performed |= g.State.Fighters[0].MoveId == id;
                    }
                    string name = def.Name + " " + MoveDemo.DisplayName(def, id);
                    Assert.IsTrue(performed, name + ": the demo never performed the move");
                    if (def.GetMove(id).Type == MoveType.Throw)
                        Assert.Greater(g.State.Fighters[1].HitSerial, hitsBefore, name + ": the throw never grabbed the dummy");
                    Assert.IsNotEmpty(MoveDemo.InputText(def, id), name + ": no input notation");
                }
            }
        }

        [Test]
        public void InputText_Examples()
        {
            var def = Characters.Get(Characters.Zen);
            Assert.AreEqual("PUNCH", MoveDemo.InputText(def, DFIMoves.StandA));
            Assert.AreEqual("FORWARD + KICK", MoveDemo.InputText(def, DFIMoves.StandFB));
            Assert.AreEqual("DOWN-FORWARD + KICK", MoveDemo.InputText(def, DFIMoves.CrouchFB));
            Assert.AreEqual("BACK + PUNCH (CLOSE)", MoveDemo.InputText(def, DFIMoves.ThrowA));
            Assert.AreEqual("AIR: DOWN + KICK", MoveDemo.InputText(def, DFIMoves.AirDB));
            Assert.AreEqual("DOWN, DOWN-FORWARD, FORWARD + KICK", MoveDemo.InputText(def, DFIMoves.QcfB));
            Assert.AreEqual("FORWARD, DOWN, DOWN-FORWARD + PUNCH", MoveDemo.InputText(def, DFIMoves.DpA));
            Assert.AreEqual("AIR: DOWN, DOWN-BACK, BACK + KICK", MoveDemo.InputText(def, DFIMoves.AirQcbB));
            Assert.AreEqual("DOWN, DOWN-FORWARD, FORWARD + SUPER (100 METER)", MoveDemo.InputText(def, DFIMoves.Super));
        }

        [Test]
        public void AllCharacters_HaveTheFullDFIMoveSet()
        {
            Assert.AreEqual(4, Characters.Count);
            string[] names = { "ZEN", "GARNET", "LUD", "NEZ" };
            for (int c = 0; c < Characters.Count; c++)
            {
                var def = Characters.Get(c);
                Assert.AreEqual(names[c], def.Name);
                Assert.AreEqual(DFIMoves.Count, def.MoveCount);
                Assert.Greater(def.GetMove(DFIMoves.Super).MeterCost, 0, def.Name + " super costs meter");
                Assert.IsNotNull(def.Animation("STAND"), def.Name + " has a stand animation");
                for (int id = 0; id < def.MoveCount; id++)
                    Assert.IsNotNull(def.Animation(def.GetMove(id).MotionName), def.Name + " animation for " + def.GetMove(id).MotionName);
            }
        }
    }
}
