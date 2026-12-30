// ProfileStoreTests.cs
// The on-disk input profiles the game uses online (ProfileStore): every match adds the opponent's inputs to their
// player profile and to the character profile, short matches are ignored, names are cleaned, and a file from
// another situation scheme or a broken file counts as no data.

using System.Collections.Generic;
using System.IO;
using DFIR.Core;
using DFIR.Core.AI;
using DFIR.Core.Prediction;
using DFIR.Core.Sim;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class ProfileStoreTests
    {
        string dir;

        [SetUp]
        public void SetUp()
        {
            dir = Path.Combine(Path.GetTempPath(), "dfir-profiles-" + System.Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }

        static (MatchSettings settings, ushort[] p1, ushort[] p2) Match(int seed)
        {
            var settings = new MatchSettings(seed, Characters.Zen, Characters.Zen, 600);
            var g = FightGame.Create(settings);
            IFighterAI a = PersonaAi.Create("ZONER"), b = new CpuAi();
            a.Reset(0, seed); b.Reset(1, seed);
            var p1 = new List<ushort>(); var p2 = new List<ushort>();
            while (!g.IsFinished)
            {
                ushort x = (ushort)InputProfile.Symbol(a.Decide(g.State)), y = (ushort)InputProfile.Symbol(b.Decide(g.State));
                p1.Add(x); p2.Add(y);
                g.Step(x, y);
            }
            return (settings, p1.ToArray(), p2.ToArray());
        }

        [Test]
        public void EveryMatch_GrowsThePlayerAndCharacterProfiles()
        {
            var store = new ProfileStore(dir);
            Assert.IsNull(store.LoadPlayer("alice", Characters.Zen));
            Assert.IsNull(store.LoadCharacter(Characters.Zen));
            Assert.IsEmpty(store.KnownPlayers());

            var m = Match(1);
            Assert.IsTrue(store.AddMatch("  Alice Smith! ", m.settings, m.p1, m.p2, m.p1.Length, 0));
            var alice = store.LoadPlayer("alice smith", Characters.Zen);
            Assert.IsNotNull(alice);
            Assert.AreEqual(1, alice.Streams);
            Assert.AreEqual(m.p1.Length - 1, alice.Frames, "every frame after the first is one observation");
            CollectionAssert.AreEqual(new[] { "ALICE_SMITH" }, store.KnownPlayers());

            var m2 = Match(2);
            Assert.IsTrue(store.AddMatch("", m2.settings, m2.p1, m2.p2, m2.p1.Length, 1));   // unknown opponent
            Assert.AreEqual(1, store.LoadPlayer("ALICE_SMITH", Characters.Zen).Streams, "an unknown opponent only feeds the character profile");
            Assert.AreEqual(2, store.LoadCharacter(Characters.Zen).Streams);

            Assert.IsFalse(store.AddMatch("bob", m.settings, m.p1, m.p2, ProfileStore.MinFrames - 1, 0), "too short to learn from");
            Assert.IsNull(store.LoadPlayer("bob", Characters.Zen));
        }

        [Test]
        public void TheStoredProfile_PredictsLikeOneBuiltDirectly()
        {
            var store = new ProfileStore(dir);
            var m = Match(3);
            store.AddMatch("carol", m.settings, m.p1, m.p2, m.p1.Length, 0);
            var direct = new InputProfile();
            direct.AddStream(m.p1, ProfileStore.Situations(m.settings, m.p1, m.p2, m.p1.Length, 0), m.p1.Length);
            var stored = store.LoadPlayer("carol", Characters.Zen);
            stored.Label = direct.Label;
            CollectionAssert.AreEqual(direct.ToBytes(), stored.ToBytes());
        }

        [Test]
        public void WindowsDeviceNames_StillGetAProfile()
        {
            var store = new ProfileStore(dir);
            var m = Match(6);
            foreach (string name in new[] { "con", "Com1", "LPT9", "nul" })
            {
                Assert.IsTrue(store.AddMatch(name, m.settings, m.p1, m.p2, m.p1.Length, 0), name);
                Assert.IsNotNull(store.LoadPlayer(name, Characters.Zen), name);
            }
            CollectionAssert.AreEqual(new[] { "COM1", "CON", "LPT9", "NUL" }, store.KnownPlayers());
            StringAssert.EndsWith("COM10.ZEN.profile", store.PlayerPath("com10", Characters.Zen), "not a device name");
            Assert.Throws<System.ArgumentException>(() => store.PlayerPath("!!", Characters.Zen));
        }

        [Test]
        public void ALockedProfile_FailsTheSave_InsteadOfWipingIt()
        {
            var store = new ProfileStore(dir);
            var m = Match(5);
            store.AddMatch("frank", m.settings, m.p1, m.p2, m.p1.Length, 0);
            string path = store.PlayerPath("frank", Characters.Zen);
            byte[] before = File.ReadAllBytes(path);
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))   // like an antivirus scan
                Assert.Throws<IOException>(() => store.AddMatch("frank", m.settings, m.p1, m.p2, m.p1.Length, 0));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path), "the profile survives");
            store.AddMatch("frank", m.settings, m.p1, m.p2, m.p1.Length, 0);
            Assert.AreEqual(2, store.LoadPlayer("frank", Characters.Zen).Streams, "merged once the lock is gone");
            Assert.IsEmpty(Directory.GetFiles(Path.GetDirectoryName(path), "*.tmp"), "no temp files left behind");
        }

        [Test]
        public void BrokenFiles_AndOtherSituationSchemes_CountAsNoData()
        {
            var store = new ProfileStore(dir);
            Directory.CreateDirectory(Path.GetDirectoryName(store.PlayerPath("dave", Characters.Zen)));
            File.WriteAllBytes(store.PlayerPath("dave", Characters.Zen), new byte[] { 1, 2, 3 });
            Assert.IsNull(store.LoadPlayer("dave", Characters.Zen));

            int scheme = Situation.Scheme;
            try
            {
                Situation.Scheme = 1;
                var m = Match(4);
                store.AddMatch("erin", m.settings, m.p1, m.p2, m.p1.Length, 0);
                Assert.IsNotNull(store.LoadPlayer("erin", Characters.Zen));
                Situation.Scheme = 2;
                Assert.IsNull(store.LoadPlayer("erin", Characters.Zen), "a scheme-1 profile means nothing to scheme 2");
                store.AddMatch("erin", m.settings, m.p1, m.p2, m.p1.Length, 0);
                Assert.AreEqual(1, store.LoadPlayer("erin", Characters.Zen).Streams, "replaced, not merged");
                var old = InputProfile.FromBytes(File.ReadAllBytes(store.PlayerPath("erin", Characters.Zen) + ".bak"));
                Assert.AreEqual(1, old.SituationScheme, "the scheme-1 profile was kept as .bak");
            }
            finally
            {
                Situation.Scheme = scheme;
            }
            Assert.AreEqual("", ProfileStore.CleanName("  !!  "));
            Assert.AreEqual("A_B-C_9", ProfileStore.CleanName("a b-c_9"));
        }
    }
}
