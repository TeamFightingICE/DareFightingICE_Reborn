// SimFingerprintTests.cs
// The simulation fingerprint (SimFingerprint) that replays are matched on instead of the game version.
//
// IF Fingerprint_IsPinned FAILS: the simulation behaves differently than before. That is fine if you meant to change
// gameplay: put the new value in Pinned below. Replays recorded before the change then stop being playable (the
// browser says so), which is correct, because they would desync.

using System.IO;
using DFIR.Core.Replay;
using DFIR.Core.Sim;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class SimFingerprintTests
    {
        const string Pinned = "S1-2564766A";

        [Test]
        public void Fingerprint_IsPinned()
        {
            Assert.AreEqual(Pinned, SimFingerprint.Compute(),
                "The simulation changed. If that was intended, update Pinned in SimFingerprintTests (see the file header).");
            Assert.AreEqual(SimFingerprint.Compute(), SimFingerprint.Value, "cached value = fresh value");
            Assert.AreEqual(SimFingerprint.Value, FightGame.Fingerprint);
        }

        [Test]
        public void ReferenceBrawls_ExerciseTheGame()
        {
            // The brawls must land hits and finish rounds in every pairing, or the fingerprint would miss combat changes.
            for (int a = 0; a < Characters.Count; a++)
                for (int b = 0; b < Characters.Count; b++)
                {
                    var g = SimFingerprint.Brawl(a, b, true, SimFingerprint.BrawlFrames);
                    var s = g.State;
                    bool damaged = s.RoundIndex > 0 || s.Fighters[0].Health < SimConstants.MaxHealth || s.Fighters[1].Health < SimConstants.MaxHealth;
                    Assert.IsTrue(damaged, $"no damage in brawl {a} vs {b}");
                }
        }

        [Test]
        public void Replays_MatchOnTheFingerprint_NotTheGameVersion()
        {
            var h = new ReplayHeader { SimVersion = SimFingerprint.Value, GameVersion = "9.9.9" };
            Assert.IsTrue(SimFingerprint.CanPlay(h), "another game version with the same simulation plays");
            h.SimVersion = "S1-00000000";
            Assert.IsFalse(SimFingerprint.CanPlay(h), "another simulation does not");
            Assert.IsFalse(SimFingerprint.CanPlay(new ReplayHeader()), "no identifier: not playable");
            Assert.IsFalse(SimFingerprint.CanPlay(new ReplayHeader { SimVersion = "0.1.5" }), "an old game version not known to match");
            Assert.IsFalse(SimFingerprint.Matches("0.1.21"), "0.1.21 (before fingerprints) is from before projectiles could juggle");
        }

        [Test]
        public void ARealReplay_RecordsTheFingerprintAndGameVersion_AndPlaysBack()
        {
            var settings = new MatchSettings(3, Characters.Garnet, Characters.Lud);
            var g = FightGame.Create(settings);
            var rec = new ReplayRecorder();
            rec.Begin(FightGame.Fingerprint, settings.ToBytes(), 1L, "A", "B", FightGame.DFIRVersion);
            uint rng = 9;
            for (int f = 0; f < 900; f++)
            {
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                ushort a = (ushort)(rng & 0xFF), b = (ushort)((rng >> 8) & 0xFF);
                g.Step(a, b);
                rec.RecordFrame(f, a, b, g.Checksum());
            }
            var data = ReplayCodec.FromBytes(ReplayCodec.ToBytes(rec.Finish(ReplayResult.None, "")));
            Assert.AreEqual(FightGame.Fingerprint, data.Header.SimVersion);
            Assert.AreEqual(FightGame.DFIRVersion, data.Header.GameVersion);
            Assert.IsTrue(SimFingerprint.CanPlay(data.Header));
            var player = new ReplayPlayer(data, bytes => FightGame.Create(MatchSettings.FromBytes(bytes)));
            while (player.StepForward()) { }
            Assert.IsFalse(player.DesyncDetected);
            Assert.AreEqual(g.Checksum(), player.Game.Checksum());
        }
    }
}
