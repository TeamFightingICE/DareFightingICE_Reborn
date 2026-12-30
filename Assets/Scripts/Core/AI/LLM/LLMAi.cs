// LlmAi.cs
// Port of TeamFightingICE/FightingLLM's LLMAgent (ai/agent.py) to this engine: a language model picks the moves.
//
// Per frame, as agent.py's processing():
//   * the AI sees the game 15 frames late, like DareFightingICE's delayed FrameData (as MctsAi), and nothing before
//     the fight starts;
//   * while the command center is still typing the last move, it plays the next key;
//   * the first move of every round is a random one of the agent's 40 actions (no model call);
//   * otherwise the next queued move, or, when the queue is empty, a new question: the prompt (LlmPrompt) of the
//     delayed frame goes to the model, the reply is parsed (LlmReply) and its first move is played, the rest queued;
//   * a failed call plays a random move (chat models) or nothing (local models), as FightingLLM.
// One deliberate difference: FightingLLM blocks inside processing() until the model answers; this game never waits
// for an AI, so the question runs in the background and the fighter sends no input until the answer arrives (DFI
// does not wait for a slow AI either). A second one: the answer's moves are played one at a time, each once the
// fighter can act (or cancel) again, so a move typed while the last one is still running is not lost. The model talks over the network (ILlmBackend), so this AI is not
// deterministic: the same match does not repeat, but its inputs are recorded like a human's, so replays still work.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DFIR.Core.Sim;

namespace DFIR.Core.AI.Llm
{
    /// <summary>Where the model runs (an OpenAI-compatible server, see the game's LlmBackend).</summary>
    public interface ILlmBackend
    {
        /// <summary>Short description for logs, e.g. "OLLAMA:MISTRAL-NEMO:12B".</summary>
        string Label { get; }

        /// <summary>
        /// True for a local fine-tuned model (FightingLLM's "local:" models): the prompt is wrapped in the training
        /// template and the reply is matched with ParseLocal; false for chat models (ParseChat).
        /// </summary>
        bool LocalFormat { get; }

        /// <summary>The model's reply to one prompt. Runs off the game thread.</summary>
        Task<string> Ask(string prompt, CancellationToken cancel);
    }

    public sealed class LlmAi : IFighterAI, IDisposable
    {
        public const int FrameDelay = 15;   // DFI sends AIs FrameData 15 frames late

        readonly ILlmBackend backend;
        readonly string style;
        readonly DfiCommandCenter commandCenter = new DfiCommandCenter();
        readonly LlmFrame[] frames = new LlmFrame[FrameDelay + 1];
        readonly List<SimBox> scratch = new List<SimBox>();
        readonly Queue<string> queued = new Queue<string>();

        int player, round, lastFrame;
        uint rng;
        bool justStarted;
        ushort lastOutput;
        Task<string> pending;
        CancellationTokenSource cancel;

        public string Name { get; }

        // ---- What happened (for logs and tests) ----
        /// <summary>Questions sent to the model this match.</summary>
        public int Questions { get; private set; }
        public int Failures { get; private set; }
        public bool Waiting => pending != null;
        public string LastPrompt { get; private set; }
        public string LastReply { get; private set; }
        public string LastMove { get; private set; }
        public string LastError { get; private set; }
        /// <summary>Called on the game thread after every answer (prompt, reply, moves) or failure (prompt, null, error).</summary>
        public Action<string, string, string> Answered;

        public LlmAi(ILlmBackend backend, string style = LlmPrompt.DefaultStyle, string name = "LLM")
        {
            this.backend = backend ?? throw new ArgumentNullException(nameof(backend));
            this.style = string.IsNullOrEmpty(style) ? LlmPrompt.DefaultStyle : style;
            Name = name;
        }

        public void Reset(int playerIndex, int seed)
        {
            player = playerIndex;
            rng = (uint)seed * 2654435761u + 0x9E3779B9u + (uint)playerIndex * 40503u;
            if (rng == 0) rng = 1;
            for (int i = 0; i < frames.Length; i++) frames[i] = default;
            round = -1;
            lastFrame = -1;
            lastOutput = 0;
            Questions = Failures = 0;
            NewRound();
        }

        void NewRound()
        {
            justStarted = true;
            queued.Clear();
            commandCenter.SkillCancel();
            CancelPending();
        }

        void CancelPending()
        {
            if (cancel != null) { cancel.Cancel(); cancel.Dispose(); cancel = null; }
            // an abandoned question may still fail: observe it so it is not reported as an unobserved task exception
            pending?.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                                  TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            pending = null;
        }

        /// <summary>Stops the question in flight (match left or restarted).</summary>
        public void Dispose() => CancelPending();

        int NextRandom(int max)
        {
            rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
            return (int)(rng % (uint)max);
        }

        public ushort Decide(GameState state)
        {
            if (state.Frame == lastFrame) return lastOutput;   // asked twice for the same frame
            lastFrame = state.Frame;
            frames[state.Frame % frames.Length] = LlmPrompt.Capture(state, scratch);

            if (state.RoundIndex != round) { round = state.RoundIndex; NewRound(); }   // agent.py round_end
            if (state.Phase != MatchPhase.Fighting) { commandCenter.SkillCancel(); CancelPending(); return lastOutput = 0; }
            int seen = state.Frame - FrameDelay;
            if (seen < 0 || !frames[seen % frames.Length].Valid || frames[seen % frames.Length].Frame != seen) return lastOutput = 0;
            int facing = state.Fighters[player].Facing;

            if (pending != null)
            {
                if (!pending.IsCompleted) return lastOutput = 0;   // FightingLLM blocks here; the game does not wait
                if (!TakeAnswer()) return lastOutput = Play(null, facing);   // no move: ask again next frame
            }

            if (commandCenter.GetSkillFlag()) return lastOutput = commandCenter.GetSkillKey();
            commandCenter.SkillCancel();

            string move;
            if (justStarted)
            {
                justStarted = false;
                move = LlmActions.AgentActions[NextRandom(LlmActions.AgentActions.Length)];
            }
            else if (queued.Count > 0)
            {
                // The answer's moves wait until the fighter can act (or cancel) again: typed while a move is still
                // running they would be lost, and a repeated button needs a release frame to count as pressed.
                if (!MctsAi.CanChooseAction(state.Fighters[player])) return lastOutput = 0;
                move = queued.Dequeue();
            }
            else
            {
                Ask(frames[seen % frames.Length]);
                return lastOutput = 0;
            }
            return lastOutput = Play(move, facing);
        }

        void Ask(in LlmFrame seen)
        {
            string prompt = LlmPrompt.Build(seen, player, style);
            if (backend.LocalFormat) prompt = LlmPrompt.Training(prompt);
            LastPrompt = prompt;
            Questions++;
            cancel = new CancellationTokenSource();
            try { pending = backend.Ask(prompt, cancel.Token); }
            catch (Exception e) { pending = Task.FromException<string>(e); }
        }

        /// <summary>Queues the moves of a finished question (played once the fighter can act). False = no move.</summary>
        bool TakeAnswer()
        {
            var task = pending;
            CancelPending();
            if (task.Status != TaskStatus.RanToCompletion)
            {
                Failures++;
                var e = task.Exception?.GetBaseException();
                LastError = e != null ? e.Message : "cancelled";
                LastReply = null;
                // agent.py: an exception picks a random move; LocalLLaMA.get_actions returns [""] (no move) instead.
                Answered?.Invoke(LastPrompt, null, LastError);
                if (backend.LocalFormat) return false;
                queued.Enqueue(LlmActions.AgentActions[NextRandom(LlmActions.AgentActions.Length)]);
                return true;
            }
            LastReply = task.Result ?? "";
            List<string> moves;
            if (backend.LocalFormat) moves = new List<string> { LlmReply.ParseLocal(LastReply) };
            else moves = LlmReply.ParseChat(LastReply);
            Answered?.Invoke(LastPrompt, LastReply, string.Join(", ", moves));
            if (moves.Count == 0) return false;   // agent.py: no move, no input
            foreach (var m in moves) queued.Enqueue(m);
            return true;
        }

        ushort Play(string move, int facing)
        {
            LastMove = move;
            if (move == null) return 0;
            var action = LlmActions.Find(move);
            if (action == null) return 0;   // not a move name: DFI's command center types nothing
            commandCenter.CommandCall(action, facing);
            return commandCenter.GetSkillKey();
        }
    }
}
