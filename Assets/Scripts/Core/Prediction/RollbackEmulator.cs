// Rollback Emulator.cs 


using System;
using DFIR.Core.Sim;


namespace DFIR.Core.Prediction
{
    public sealed class RollbackStats
    {
        public int Frames;
        public int GuessedFrames;
        public int WrongGuesses;
        public int Rollbacks;
        public long ResimulatedFrames;
        public int MaxRollback;
        public int StallFrames;
        public int VisibleRollbacks;
        public long PopPixels;
        public int GhostHits;
        public int Matches;
        public int Desyncs;

        public readonly int[] RollbackLengths = new int[LengthBuckets];
        public readonly int[] PopSizes = new int[PopBucketEdges.Length];
        public long WrongFramesShown;

        public const int Missed = 0, Phantom = 1, WrongChange = 2, ErrorTypes = 3;
        public static readonly string[] ErrorTypeNames = { "Missed change", "Phantom change", "Wrong change" };
        public int[] RollbacksByType = new int[ErrorTypes];
        public readonly int[] VisibleByType = new int[ErrorTypes];
        public readonly int[] WrongFramesByType = new int[ErrorTypes];
        public readonly int[] GhostHitsByType = new int[ErrorTypes];

        public readonly int[] EarlyRollbacks = new int[EarlyWindowFrames.Length];
        public static readonly int[] EarlyWindowFrames = { 600, 1800, 3600 };

        public readonly int[] EarlyMatches = new int[EarlyWindowFrames.Length];

        public double EarlyRollbacksPerMinute(int w) =>
            EarlyMatches[w] == 0 ? 0 : EarlyRollbacks[w] * 3600.0 / ((double)EarlyMatches[w] * EarlyWindowFrames[w]);

        public const int LengthBuckets = 17;
        public static readonly int[] PopBucketEdges = { 0, 1, 2, 4, 8, 16, 32, 64, 128 };

        public static int PopBucket(int pixels)
        {
            int b = 0;
            while (b + 1 < PopBucketEdges.Length && pixels >= PopBucketEdges[b + 1]) b++;
            return b;
        }

        public void Add(RollbackStats o)
        {
            Frames += o.Frames;
            GuessedFrames += o.GuessedFrames;
            WrongGuesses += o.WrongGuesses;
            Rollbacks += o.Rollbacks;
            ResimulatedFrames += o.ResimulatedFrames;
            MaxRollback = Math.Max(MaxRollback, o.MaxRollback);
            StallFrames += o.StallFrames;
            VisibleRollbacks += o.VisibleRollbacks;
            PopPixels += o.PopPixels;
            GhostHits += o.GhostHits;
            Matches += o.Matches;
            Desyncs += o.Desyncs;

            for (int i = 0; i < LengthBuckets; i++) RollbackLengths[i] += o.RollbackLengths[i];
            for (int i = 0; i < PopSizes.Length; i++) PopSizes[i] += o.PopSizes[i];
            WrongFramesShown += o.WrongFramesShown;
            for (int i = 0; i < ErrorTypes; i++)
            {
                RollbacksByType[i] += o.RollbacksByType[i];
                VisibleByType[i] += o.VisibleByType[i];
                WrongFramesByType[i] += o.WrongFramesByType[i];
                GhostHitsByType[i] += o.GhostHitsByType[i];
            }
            for (int i = 0; i < EarlyRollbacks.Length; i++) { EarlyRollbacks[i] += o.EarlyRollbacks[i]; EarlyMatches[i] += o.EarlyMatches[i]; }
        }

        public int RollbackLengthQuantile(double quantile) => Quantile(RollbackLengths, quantile, i => i);

        public int PopQuantile(double q) => Quantile(PopSizes, q, i => PopBucketEdges[i]);

        static int Quantile(int[] history, double quantile, Func<int, int> value)
        {
            long total = 0;
            foreach (int c in history) total += c;
            if (total == 0) return 0;
            long need = Math.Max(1, (long)Math.Ceiling(quantile * total)), seen = 0;
            for (int i = 0; i < history.Length; i++)
            {
                seen += history[i];
                if (seen >= need) return value(i);
            }
            return value(history.Length - 1);
        }

        public double ShareOfPopsAtLeast(int pixels)
        {
            if (Rollbacks == 0) return 0;
            long n = 0;
            for (int i = PopBucket(pixels); i < PopSizes.Length; i++) n += PopSizes[i];
            return (double)n / Rollbacks;
        }

        public double WrongFramesShownPerMinute => PerMinute(WrongFramesShown);
        public double StallShare => Frames == 0 ? 0 : (double)StallFrames / Frames;

        public double PerMinute(double x) => Frames == 0 ? 0 : x * 3600.0 / Frames;
        public double RollbacksPerMinute => PerMinute(Rollbacks);
        public double ResimFramesPerSecond => Frames == 0 ? 0 : ResimulatedFrames * 60.0 / Frames;
        public double MeanRollback => Rollbacks == 0 ? 0 : (double)ResimulatedFrames / Rollbacks;
        public double WrongGuessRate => GuessedFrames == 0 ? 0 : (double)WrongGuesses / GuessedFrames;
        public double VisibleRollbacksPerMinute => PerMinute(VisibleRollbacks);
        public double GhostHitsPerMinute => PerMinute(GhostHits);
        public double MeanPop => Rollbacks == 0 ? 0 : (double)PopPixels / Rollbacks;
    }

    public sealed class NetworkCondition
    {
        public string Name = "";
        public int RttMs, JitterMs, LossPermille, FrameDelay;

        public int BaseOneWayMs;

        public NetworkCondition() { }
        public NetworkCondition(string name, int rttMs, int jitterMs, int lossPermille, int frameDelay, int baseOneWayMs = 0)
        {
            Name = name; RttMs = rttMs; JitterMs = jitterMs; LossPermille = lossPermille; FrameDelay = frameDelay; BaseOneWayMs = baseOneWayMs;
        }

        public static NetworkCondition[] RelayPresets(int frameDelay) => new[]
        {
            new NetworkCondition("GOOD", 40, 4, 0, frameDelay),
            new NetworkCondition("Average", 90, 10, 5, frameDelay),
            new NetworkCondition("POOR", 160, 25, 20, frameDelay),
            new NetworkCondition("BAD", 250, 45, 50, frameDelay)
        };

        public override string ToString() =>
            string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} (+{1} ms ping, {2} ms jitter, {3:0.#}‰ loss, delay {4})"
                            , Name, RttMs, JitterMs, LossPermille / 10.0, FrameDelay);

    }

    public static class RollbackEmulator
    {
        public const int MaxPredictionFrames = 8;

        const int MinRing = 64;
        const int Px = SimConstants.SubPixelsPerPixel;
        public static int[] Arrivals(int frames, int lag, int jitter, int seed)
        {
            var a = new int[frames];
            uint rng = (uint)seed * 2654435761u + 12345u;
            if (rng == 0) rng = 1;
            int last = int.MinValue;
            for (int f = 0; f < frames; f++)
            {
                int extra = 0;
                if (jitter > 0)
                {
                    rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                    extra = (int)(rng % (uint)(jitter + 1));
                }
                int t = f + Math.Max(0, lag) + extra;
                if (t < last) t = last;
                a[f] = last = t;
            }
            return a;
        }

        public static int[] NetworkArrivals(int frames, NetworkCondition condition, int seed)
        {
            if (condition == null) throw new ArgumentNullException(nameof(condition));
            if (condition.FrameDelay < 0) throw new ArgumentOutOfRangeException(nameof(condition.FrameDelay));

            var toLocal = new Link(condition, (uint)seed * 2246822519u + 374761393u);
            var toRemote = new Link(condition, ((uint)seed ^ 0x5bd1e995u) * 2654435761u + 2246822519u);

            var a = new int[frames];
            for (int f = 0; f < frames; f++) a[f] = int.MaxValue;
            int localNext = 0, remoteNext = 0;
            int localHas = -1, remoteHas = -1;
            int cap = frames * 20 + 6000;
            for (int w = 0; localHas < frames - 1 && w < cap; w++)
            {
                int got = toLocal.Receive(w);
                for (int f = localHas + 1; f <= Math.Min(got, frames - 1); f++) a[f] = w;
                localHas = Math.Max(localHas, Math.Min(got, frames - 1));
                remoteHas = Math.Max(remoteHas, toRemote.Receive(w));

                if (localNext < frames && !Stalls(localNext, localHas)) localNext++;
                if (remoteNext < frames && !Stalls(remoteNext, remoteHas)) remoteNext++;
                toRemote.Send(w, localNext - 1 + condition.FrameDelay);
                toLocal.Send(w, remoteNext - 1 + condition.FrameDelay);
            }
            for (int f = 0; f < frames; f++) if (a[f] == int.MaxValue) a[f] = cap;
            return a;
        }

        static bool Stalls(int f, int lastReceived) => f >= MaxPredictionFrames && f - lastReceived >= MaxPredictionFrames;

        sealed class Link
        {
            const double FrameMs = 1000.0 / 60.0;
            readonly NetworkCondition condition;
            uint rng;
            int drawn;
            readonly System.Collections.Generic.List<(int Arrive, int Holds)> inFlight = new System.Collections.Generic.List<(int Arrive, int Holds)>();
            int received = -1;

            public Link(NetworkCondition condition, uint seed)
            {
                this.condition = condition;
                rng = seed == 0 ? 1 : seed;
                for (int i = 0; i < condition.FrameDelay; i++) Draw();
            }

            int Draw()
            {
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                bool lost = condition.LossPermille > 0 && rng % 1000 < (uint)condition.LossPermille;
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                double ms = condition.BaseOneWayMs + condition.RttMs / 2.0 + (condition.JitterMs > 0 ? rng % (uint)(condition.JitterMs + 1) : 0);
                drawn++;
                return lost ? -1 : (int)Math.Ceiling(ms / FrameMs - 1e-9);
            }

            public void Send(int w, int holds)
            {
                int latency = Draw();
                if (latency >= 0 && holds > received) inFlight.Add((w + Math.Max(1, latency), holds));
            }

            public int Receive(int w)
            {
                for (int i = inFlight.Count - 1; i >= 0; i--)
                    if (inFlight[i].Arrive <= w) { received = Math.Max(received, inFlight[i].Holds); inFlight.RemoveAt(i); }
                return received;
            }
        }

        public static RollbackStats Run(MatchSettings settings, ushort[][] inputs, int frames, int remote, IInputPredictor predictor,
                                        int[] arrival, Func<GameState, int, uint> extra = null)
        {
            if (frames > inputs[0].Length || frames > inputs[1].Length || frames > arrival.Length)
                throw new ArgumentException("Frames exceed input or arrival array length.");
            var run = new Emulation(settings, inputs, frames, remote, predictor, arrival, extra);
            return run.Execute();
        }

        sealed class Emulation : IExtraHistory
        {
            readonly FightGame game;
            readonly MatchSettings settings;
            readonly ushort[] truth, local;
            readonly int frames, remote;
            readonly IInputPredictor predictor;
            readonly int[] arrival;
            readonly ushort[] used;
            readonly int Ring;
            readonly byte[][] before;
            readonly int[] beforeFrame;
            readonly int[] situationBefore;
            readonly Func<GameState, int, uint> extra;
            readonly uint[] extraBefore;
            readonly RollbackStats stats = new RollbackStats();
            int lastConfirmed = -1;
            int simulating = -1;

            public Emulation(MatchSettings settings, ushort[][] inputs, int frames, int remote, IInputPredictor predictor,
                             int[] arrival, Func<GameState, int, uint> extra)
            {
                this.extra = extra;
                extraBefore = extra != null ? new uint[frames + 1] : null;
                this.settings = settings;
                game = FightGame.Create(settings);
                truth = inputs[remote];
                local = inputs[1 - remote];
                this.frames = frames;
                this.remote = remote;
                this.predictor = predictor;
                this.arrival = arrival;
                used = new ushort[frames];
                situationBefore = new int[frames + 1];
                int maxLag = 0;
                for (int f = 0; f < frames; f++) maxLag = Math.Max(maxLag, arrival[f] - f);
                Ring = Math.Max(MinRing, maxLag + 2);
                before = new byte[Ring][];
                beforeFrame = new int[Ring];
                for (int i = 0; i < Ring; i++) beforeFrame[i] = -1;
            }

            public int LastConfirmed => lastConfirmed;

            public ushort Confirmed(int frame)
            {
                if (frame < 0 || frame > lastConfirmed) throw new InvalidOperationException("Frame is not confirmed.");
                return truth[frame];
            }

            public int SituationBefore(int frame)
            {
                if (frame < 0 || frame > simulating) throw new InvalidOperationException("Frame is not simulated.");
                return situationBefore[frame];
            }

            public uint ExtraBefore(int frame)
            {
                if (frame < 0 || frame > simulating) throw new InvalidOperationException("Frame is not simulated.");
                return extraBefore != null ? extraBefore[frame] : 0;
            }

            public RollbackStats Execute()
            {
                predictor.BeginMatch();
                stats.Frames = frames;
                for (int w = 0; w < RollbackStats.EarlyWindowFrames.Length; w++)
                    if (frames >= RollbackStats.EarlyWindowFrames[w]) stats.EarlyMatches[w] = 1;

                for (int w = 0, t = 0; t < frames; w++)
                {
                    Receive(w, t);
                    if (t >= MaxPredictionFrames && t - lastConfirmed >= MaxPredictionFrames) { stats.StallFrames++; continue; }
                    Simulate(t);
                    t++;
                }
                Receive(int.MaxValue, frames);

                var check = FightGame.Create(settings);
                for (int f = 0; f < frames; f++)
                {
                    ushort r = (ushort)InputProfile.Symbol(truth[f]), l = (ushort)InputProfile.Symbol(local[f]);
                    check.Step(remote == 0 ? r : l, remote == 0 ? l : r);
                }
                stats.Matches = 1;
                stats.Desyncs = check.Checksum() == game.Checksum() ? 0 : 1;
                return stats;
            }

            void Receive(int t, int now)
            {
                int firstWrong = -1;
                while (lastConfirmed + 1 < frames && arrival[lastConfirmed + 1] <= t)
                {
                    int f = ++lastConfirmed;
                    if (f >= now) continue;
                    stats.GuessedFrames++;
                    if (used[f] != InputProfile.Symbol(truth[f]))
                    {
                        stats.WrongGuesses++;
                        if (firstWrong < 0) firstWrong = f;
                    }
                }
                if (firstWrong >= 0) Rollback(firstWrong, now);
            }

            void Rollback(int from, int now)
            {
                int depth = now - from;
                if (depth >= Ring) throw new InvalidOperationException("Rollback depth exceeds ring buffer size.");
                var s = game.State;
                Snapshot(s, out var shown);

                int before0 = from > 0 ? InputProfile.Symbol(truth[from - 1]) : 0, real = InputProfile.Symbol(truth[from]);
                int type = used[from] == before0 ? RollbackStats.Missed : real == before0 ? RollbackStats.Phantom : RollbackStats.WrongChange;

                int slot = from % Ring;
                if (beforeFrame[slot] != from) throw new InvalidOperationException("Rollback slot mismatch.");
                game.LoadState(before[slot]);
                for (int f = from; f < now; f++) Simulate(f);

                stats.Rollbacks++;
                stats.ResimulatedFrames += depth;
                for (int w = 0; w < RollbackStats.EarlyWindowFrames.Length; w++)
                    if (stats.EarlyMatches[w] > 0 && from < RollbackStats.EarlyWindowFrames[w]) stats.EarlyRollbacks[w]++;
                if (depth > stats.MaxRollback) stats.MaxRollback = depth;
                Snapshot(s, out var fixedView);
                int pop = 0;
                bool visible = false, ghost = false;
                for (int i = 0; i < 2; i++)
                {
                    int jump = (Math.Abs(shown[i].X - fixedView[i].X) + Math.Abs(shown[i].Y - fixedView[i].Y)) / Px;
                    if (jump > pop) pop = jump;
                    if (jump > 0 || shown[i].Action != fixedView[i].Action || shown[i].MoveId != fixedView[i].MoveId) visible = true;
                    if (shown[i].Health != fixedView[i].Health) ghost = true;
                }
                stats.PopPixels += pop;
                stats.PopSizes[RollbackStats.PopBucket(pop)]++;
                stats.RollbackLengths[Math.Min(depth, RollbackStats.LengthBuckets - 1)]++;
                if (visible) { stats.VisibleRollbacks++; stats.WrongFramesShown += depth; }
                if (ghost) stats.GhostHits++;
                stats.RollbacksByType[type]++;
                if (visible) { stats.VisibleByType[type]++; stats.WrongFramesByType[type] += depth; }
                if (ghost) { stats.GhostHitsByType[type]++; }
            }

            void Simulate(int frame)
            {
                int slot = frame % Ring;
                before[slot] = game.SaveState();
                beforeFrame[slot] = frame;
                situationBefore[frame] = Situation.Of(game.State, remote);
                if (extra != null) extraBefore[frame] = extra(game.State, remote);
                simulating = frame;
                ushort r = frame <= lastConfirmed ? (ushort)InputProfile.Symbol(truth[frame]) : (ushort)InputProfile.Symbol(predictor.Predict(this, frame));
                used[frame] = r;
                ushort l = (ushort)InputProfile.Symbol(local[frame]);
                if (remote == 0) game.Step(r, l); else game.Step(l, r);
            }

            struct View { public int X, Y, Health, MoveId; public FighterAction Action; }

            static void Snapshot(GameState s, out View[] v)
            {
                v = new View[2];
                for (int i = 0; i < 2; i++)
                {
                    var f = s.Fighters[i];
                    v[i] = new View { X = f.X, Y = f.Y, Health = f.Health, MoveId = f.MoveId, Action = f.Action };
                }
            }
        }
    }
}
