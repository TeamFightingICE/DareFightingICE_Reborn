// MctsAi.cs
// Port of DareFightingICE's sample Monte-Carlo tree search AI (TeamFightingICE/MctsAi23i: MctsAi23i.java and
// Node.java) to this engine. The algorithm, its constants and its quirks are DFI's; the simulator is this game's
// own FightGame (a private copy, stepped with real inputs, so playouts follow the real rules exactly).
//
// Per decision (DFI MctsAi23i.processing):
//   * the AI sees the game FrameDelay (15) frames late, like DFI's delayed FrameData, and first simulates
//     FrameAhead (14) frames forward with no new actions (each fighter keeps holding its last input) to estimate now;
//   * while the CommandCenter is still typing the last command, it just plays the next key;
//   * otherwise it builds a fresh tree: the root's children are its actions (ground or air set, filtered by meter;
//     the super first on the ground), selection by UCB1 (C = 3, unvisited children 9999 + random 0..49), a child
//     expands after 10 visits, the tree is at most 2 actions deep, and a playout queues the node's actions plus random
//     ones up to 5 for us and 5 random ones for the opponent and simulates 60 frames.
//     Score = (my HP change) - (opponent's HP change). 23 iterations. The most visited child is played.
//   * DFI quirk kept: at the depth limit a node that already has children runs a playout but its score is dropped.
//
// Adaptations to this engine (all deliberate):
//   * actions: DfiActions (DFI names and keys; no DASH / BACK_STEP / AIR_GUARD here, the parry added);
//   * the first key of a new command is played on the decision frame (DFI sends an empty key that frame); here
//     blocking only works while back is HELD, so an empty frame between guard commands would drop the guard;
//   * when the AI can't act at the estimated present (stun, knockdown, mid-move without a cancel) it skips the search
//     and holds back (down-back if crouching), i.e. keeps guarding, instead of searching for a key that is discarded;
//   * the random number generator is seeded (Reset), so the same seed gives the same match;
//   * DFI's 16.5 ms per-decision time limit is optional (TimeLimitMs, 0 = off, the default): with a time limit the
//     result depends on the PC's speed, so balance reports and tests use the iteration limit only.
// A property of DFI's 23-iteration limit, kept as is: there are more root actions (24-26) than iterations, and an
// unvisited child always wins the selection, so every child is visited at most once and "most visited" falls back to
// the first visited child in list order (usually the first ground action, STAND_D_DB_BA). That is why MctsAi23i is the
// competition's WEAKENED baseline. new MctsAi(200) ("MCTS200") runs the same algorithm with enough iterations to
// actually compare actions; it stands in for DFI's original time-limited MctsAi (16.5 ms per decision) reproducibly.
//
// DFI's Simulator also turns queued actions into CommandCenter keys and starts the next action when the character
// can perform it (dropping it when the character is free but can't), so the playouts here match DFI's semantics.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using DFIR.Core.Sim;

namespace DFIR.Core.AI
{
    public sealed class MctsAi : IFighterAI
    {
        // ---- MctsAi23i.java / Node.java constants ----
        public const int FrameDelay = 15;          // DFI sends AIs FrameData 15 frames late
        public const int FrameAhead = 14;          // MctsAi23i.FRAME_AHEAD
        public const double UcbC = 3.0;            // Node.UCB_C
        public const int TreeDepth = 2;            // Node.UCT_TREE_DEPTH
        public const int CreateNodeThreshold = 10; // Node.UCT_CREATE_NODE_THRESHOULD
        public const int SimulationFrames = 60;    // Node.SIMULATION_TIME
        public const int PlayoutActions = 5;       // actions queued per side in a playout
        public const int DefaultIterations = 23;   // Node.ITERATION_LIMIT

        readonly string name;
        readonly int iterationLimit;

        /// <summary>DFI's UCT_TIME (16.5 ms) as an optional extra limit; 0 = iterations only (reproducible).</summary>
        public double TimeLimitMs;

        sealed class Node
        {
            public Node Parent;
            public Node[] Children;
            public int Depth, Games;
            public double Ucb, Score;
            public readonly List<DfiAction> Selected = new List<DfiAction>();
        }

        // Match state
        int player;
        uint rng;
        readonly DfiCommandCenter commandCenter = new DfiCommandCenter();
        readonly StateWriter writer = new StateWriter(1024);
        readonly byte[][] snapshots = new byte[FrameDelay + 1][];
        readonly int[] snapshotFrames = new int[FrameDelay + 1];
        int lastFrame = -1;
        ushort lastOutput;

        // Search state (one private simulator per AI)
        FightGame sim;
        byte[] root;
        int myOriginalHp, oppOriginalHp;
        readonly List<DfiAction> myActions = new List<DfiAction>(32);
        readonly List<DfiAction> oppActions = new List<DfiAction>(32);
        readonly Queue<DfiAction> myQueue = new Queue<DfiAction>(8);
        readonly Queue<DfiAction> oppQueue = new Queue<DfiAction>(8);
        readonly DfiCommandCenter myPlayoutCc = new DfiCommandCenter();
        readonly DfiCommandCenter oppPlayoutCc = new DfiCommandCenter();
        readonly Stopwatch clock = new Stopwatch();

        /// <summary>Decisions searched so far (diagnostics).</summary>
        public long Searches { get; private set; }
        /// <summary>Frames simulated by the search so far (diagnostics).</summary>
        public long SimulatedFrames { get; private set; }
        /// <summary>When set, counts the chosen action names (diagnostics).</summary>
        public Dictionary<string, int> ChoiceLog;

        public MctsAi() : this(DefaultIterations, "MCTS") { }

        public MctsAi(int iterations, string name = null)
        {
            if (iterations < 1) throw new ArgumentOutOfRangeException(nameof(iterations));
            iterationLimit = iterations;
            this.name = name ?? (iterations == DefaultIterations ? "MCTS" : "MCTS" + iterations);
        }

        public string Name => name;
        public int IterationLimit => iterationLimit;

        public void Reset(int playerIndex, int seed)
        {
            player = playerIndex;
            rng = (uint)seed * 2246822519u + 0x165667B1u + (uint)playerIndex * 3266489917u;
            if (rng == 0) rng = 1;
            commandCenter.SkillCancel();
            for (int i = 0; i < snapshots.Length; i++) { snapshots[i] = null; snapshotFrames[i] = -1; }
            lastFrame = -1;
            lastOutput = 0;
        }

        uint NextUInt()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return rng;
        }

        int Next(int max) => (int)(NextUInt() % (uint)max);

        // ------------------------------------------------------------------
        // MctsAi23i.processing

        public ushort Decide(GameState state)
        {
            if (state.Frame == lastFrame) return lastOutput;   // asked twice for the same frame (session stall)
            lastFrame = state.Frame;
            Remember(state);

            // canProcessing: DFI's frame data is empty outside the fight and for the first frames.
            if (state.Phase != MatchPhase.Fighting) { commandCenter.SkillCancel(); return lastOutput = 0; }
            byte[] delayed = Snapshot(state.Frame - FrameDelay);
            if (delayed == null) return lastOutput = 0;

            if (commandCenter.GetSkillFlag()) return lastOutput = commandCenter.GetSkillKey();
            commandCenter.SkillCancel();

            // mctsPrepare: simulate FrameAhead frames with no new actions from the delayed state.
            EnsureSimulator(state);
            sim.LoadState(delayed);
            var s = sim.State;
            ushort hold0 = s.Fighters[0].CurrentInput, hold1 = s.Fighters[1].CurrentInput;
            for (int i = 0; i < FrameAhead; i++) sim.Step(hold0, hold1);
            SimulatedFrames += FrameAhead;

            var me = s.Fighters[player];
            var opp = s.Fighters[1 - player];
            if (!CanChooseAction(me))
                return lastOutput = me.Airborne ? (ushort)0 : DfiCommandCenter.Absolute(me.Crouching ? 1 : 4, me.Facing);

            root = sim.SaveState();
            myOriginalHp = me.Health;
            oppOriginalHp = opp.Health;
            SetActions(myActions, me);
            SetActions(oppActions, opp);
            if (myActions.Count == 0) return lastOutput = 0;

            int facing = me.Facing;   // Mcts() steps sim.State (and so 'me') through its playouts
            var best = Mcts();
            Searches++;
            if (ChoiceLog != null) { ChoiceLog.TryGetValue(best.Name, out int n); ChoiceLog[best.Name] = n + 1; }
            commandCenter.CommandCall(best, facing);
            return lastOutput = commandCenter.GetSkillKey();
        }

        void Remember(GameState state)
        {
            int slot = state.Frame % snapshots.Length;
            writer.Reset();
            state.Write(writer);
            snapshots[slot] = writer.ToArray();
            snapshotFrames[slot] = state.Frame;
        }

        byte[] Snapshot(int frame)
        {
            if (frame < 0) return null;
            int slot = frame % snapshots.Length;
            return snapshotFrames[slot] == frame ? snapshots[slot] : null;
        }

        void EnsureSimulator(GameState state)
        {
            if (sim == null) sim = FightGame.Create(new MatchSettings(1, state.Fighters[0].CharacterId, state.Fighters[1].CharacterId));
        }

        // setMyAction / setOppAction: air set when airborne, ground set (super first) otherwise; meter filter.
        static void SetActions(List<DfiAction> list, Fighter f)
        {
            list.Clear();
            var def = Characters.Get(f.CharacterId);
            if (f.Airborne)
            {
                foreach (var a in DfiActions.Air) if (Affordable(def, a, f)) list.Add(a);
            }
            else
            {
                if (Affordable(def, DfiActions.Super, f)) list.Add(DfiActions.Super);
                foreach (var a in DfiActions.Ground) if (Affordable(def, a, f)) list.Add(a);
            }
        }

        static bool Affordable(CharacterDef def, DfiAction a, Fighter f)
        {
            int id = DfiActions.MoveIdOf(f.CharacterId, a);
            return id < 0 || def.GetMove(id).MeterCost <= f.Meter;
        }

        // ------------------------------------------------------------------
        // Node.mcts / uct / createNode / playout / getBestVisitAction

        DfiAction Mcts()
        {
            var rootNode = new Node { Depth = 0 };
            CreateNode(rootNode);
            if (TimeLimitMs > 0) clock.Restart();
            for (int i = 0; i < iterationLimit; i++)
            {
                if (TimeLimitMs > 0 && clock.Elapsed.TotalMilliseconds > TimeLimitMs) break;
                Uct(rootNode);
            }
            // Robust child: the first child with the most visits.
            int bestGames = -9999, best = 0;
            for (int i = 0; i < rootNode.Children.Length; i++)
                if (bestGames < rootNode.Children[i].Games) { bestGames = rootNode.Children[i].Games; best = i; }
            return myActions[best];
        }

        void CreateNode(Node node)
        {
            node.Children = new Node[myActions.Count];
            for (int i = 0; i < node.Children.Length; i++)
            {
                var child = new Node { Parent = node, Depth = node.Depth + 1 };
                child.Selected.AddRange(node.Selected);
                child.Selected.Add(myActions[i]);
                node.Children[i] = child;
            }
        }

        double Uct(Node node)
        {
            Node selected = null;
            double bestUcb = -99999;
            foreach (var child in node.Children)
            {
                if (child.Games == 0) child.Ucb = 9999 + Next(50);
                else child.Ucb = child.Score / child.Games + UcbC * Math.Sqrt(2 * Math.Log(node.Games) / child.Games);
                if (bestUcb < child.Ucb)
                {
                    selected = child;
                    bestUcb = child.Ucb;
                }
            }

            double score = 0;
            if (selected.Games == 0) score = Playout(selected);
            else if (selected.Children == null)
            {
                if (selected.Depth < TreeDepth && CreateNodeThreshold <= selected.Games)
                {
                    CreateNode(selected);
                    score = Uct(selected);
                }
                else score = Playout(selected);
            }
            else
            {
                if (selected.Depth < TreeDepth) score = Uct(selected);
                else Playout(selected);   // DFI quirk: this playout's score is discarded
            }

            selected.Games++;
            selected.Score += score;
            if (node.Depth == 0) node.Games++;
            return score;
        }

        double Playout(Node node)
        {
            myQueue.Clear();
            oppQueue.Clear();
            foreach (var a in node.Selected) myQueue.Enqueue(a);
            for (int i = 0; i < PlayoutActions - node.Selected.Count; i++) myQueue.Enqueue(myActions[Next(myActions.Count)]);
            for (int i = 0; i < PlayoutActions; i++) oppQueue.Enqueue(oppActions[Next(oppActions.Count)]);

            // Simulator.simulate(frameData, playerNumber, mAction, oppAction, 60)
            sim.LoadState(root);
            myPlayoutCc.SkillCancel();
            oppPlayoutCc.SkillCancel();
            var s = sim.State;
            for (int f = 0; f < SimulationFrames; f++)
            {
                ushort mine = Feed(myQueue, myPlayoutCc, s.Fighters[player], s.Projectiles[player].Active);
                ushort theirs = Feed(oppQueue, oppPlayoutCc, s.Fighters[1 - player], s.Projectiles[1 - player].Active);
                if (player == 0) sim.Step(mine, theirs); else sim.Step(theirs, mine);
            }
            SimulatedFrames += SimulationFrames;

            // getScore
            return (s.Fighters[player].Health - myOriginalHp) - (s.Fighters[1 - player].Health - oppOriginalHp);
        }

        /// <summary>
        /// SimFighting.processingCommands for one side: start the next queued action when the character can perform
        /// it and no command is being typed; drop it when the character is free but can't perform it.
        /// </summary>
        static ushort Feed(Queue<DfiAction> queue, DfiCommandCenter cc, Fighter f, bool projectileOnScreen)
        {
            if (queue.Count > 0 && !cc.GetSkillFlag())
            {
                var next = queue.Peek();
                if (Able(f, next, projectileOnScreen)) cc.CommandCall(queue.Dequeue(), f.Facing);
                else if (IsControl(f)) queue.Dequeue();
            }
            return cc.GetSkillKey();
        }

        // ------------------------------------------------------------------
        // DFI's isControl / ableAction in this engine's terms

        internal static bool GroundFree(Fighter f) =>
            !f.Airborne && (f.Action == FighterAction.Idle || f.Action == FighterAction.WalkForward ||
                            f.Action == FighterAction.WalkBackward|| f.Action == FighterAction.Crouch);

        /// <summary>DFI isControl: the character takes new actions right now.</summary>
        internal static bool IsControl(Fighter f) => GroundFree(f) || f.Action == FighterAction.Jump;

        /// <summary>Can the fighter take any action (free, or in a move that can be cancelled)? Decides whether to search.</summary>
        internal static bool CanChooseAction(Fighter f)
        {
            if (IsControl(f)) return true;
            if (f.Action != FighterAction.Attack || !f.MoveConnected || f.MoveParried) return false;
            var m = Characters.Get(f.CharacterId).GetMove(f.MoveId);
            return m != null && m.CancelLevel >= 0 && f.MoveFrame >= m.CancelFrame;
        }

        /// <summary>DFI ableAction: enough meter, and free (or the current move can be cancelled into it).</summary>
        internal static bool Able(Fighter f, DfiAction a, bool projectileOnScreen)
        {
            if (a.Air != f.Airborne) return false;
            var def = Characters.Get(f.CharacterId);
            if (a.Type != DfiActionType.Move)
                return a.Air ? f.Action == FighterAction.Jump : GroundFree(f);

            int id = DfiActions.MoveIdOf(f.CharacterId, a);
            if (id < 0) return false;
            var m = def.GetMove(id);
            if (m.MeterCost > f.Meter) return false;
            // One projectile at a time: the game would turn the button into a normal instead.
            if (m.Projectile != null && m.MeterCost == 0 && projectileOnScreen) return false;

            if (a.Air ? f.Action == FighterAction.Jump && !f.AirAttackUsed : GroundFree(f)) return true;
            if (f.Action != FighterAction.Attack || !f.MoveConnected || f.MoveParried) return false;
            var cur = def.GetMove(f.MoveId);
            return cur != null && cur.CancelLevel >= 0 && f.MoveFrame >= cur.CancelFrame && m.MotionLevel <= cur.CancelLevel;
        }
    }
}
