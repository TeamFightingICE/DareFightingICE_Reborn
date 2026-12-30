// GgpoSessionBase.cs

using System;
using System.Runtime.InteropServices;
using System.Threading;
using AOT;
using DFIR.Core;
using DFIR.Core.Prediction;

namespace DFIR.Netcode
{
    public abstract class GgpoSessionBase : ISession
    {
        public const string GameName = "DFIR";
        public const int NumPlayers = 2;
        public const int InputSize = 2;

        [ThreadStatic] static GgpoSessionBase s_current;
        static int s_outstandingBuffers;

        static readonly GGPOBeginGameCallback s_beginGame = OnBeginGame;
        static readonly GGPOSaveGameStateCallback s_saveGameState = OnSaveGameState;
        static readonly GGPOLoadGameStateCallback s_loadGameState = OnLoadGameState;
        static readonly GGPOLogGameStateCallback s_logGameState = OnLogGameState;
        static readonly GGPOFreeBufferCallback s_freeBuffer = OnFreeBuffer;
        static readonly GGPOAdvanceFrameCallback s_advanceFrame = OnAdvanceFrame;
        static readonly GGPOOnEventCallback s_onEvent = OnEvent;
        static readonly GGPOPredictInputCallback s_predictInput = OnPredictInput;
        static IntPtr s_predictInputPtr;
        static GGPOSessionCallbacks s_callbacks;
        static bool s_callbacksBuilt;

        public static int OutstandingNativeBuffers => Volatile.Read(ref s_outstandingBuffers);

        public static GGPOSessionCallbacks Callbacks
        {
            get
            {
                if (!s_callbacksBuilt)
                {
                    s_callbacks = new GGPOSessionCallbacks
                    {
                        begin_game = Marshal.GetFunctionPointerForDelegate(s_beginGame),
                        save_game_state = Marshal.GetFunctionPointerForDelegate(s_saveGameState),
                        load_game_state = Marshal.GetFunctionPointerForDelegate(s_loadGameState),
                        log_game_state = Marshal.GetFunctionPointerForDelegate(s_logGameState),
                        free_buffer = Marshal.GetFunctionPointerForDelegate(s_freeBuffer),
                        advance_frame = Marshal.GetFunctionPointerForDelegate(s_advanceFrame),
                        on_event = Marshal.GetFunctionPointerForDelegate(s_onEvent),
                    };
                    s_callbacksBuilt = true;
                }
                return s_callbacks;
            }
        }

        [MonoPInvokeCallback(typeof(GGPOBeginGameCallback))]
        static bool OnBeginGame(IntPtr session) => true;

        [MonoPInvokeCallback(typeof(GGPOSaveGameStateCallback))]
        static bool OnSaveGameState(IntPtr buffer, IntPtr len, IntPtr checksum, int frame)
        {
            var s = s_current;
            if (buffer == IntPtr.Zero || len == IntPtr.Zero || checksum == IntPtr.Zero)
            {
                s?.Fail(new InvalidOperationException("GGPO passed a null save-state pointer"));
                return false;
            }
            try
            {
                if (s != null) return s.HandleSave(buffer, len, checksum, frame);
            }
            catch (Exception e)
            {
                s.Fail(e);
            }
            try { WriteDummyState(buffer, len, checksum); }
            catch (Exception) { }
            return false;
        }

        [MonoPInvokeCallback(typeof(GGPOLoadGameStateCallback))]
        static bool OnLoadGameState(IntPtr buffer, int len)
        {
            var s = s_current;
            return s != null && s.HandleLoad(buffer, len);
        }

        [MonoPInvokeCallback(typeof(GGPOLogGameStateCallback))]
        static bool OnLogGameState(IntPtr filename, IntPtr buffer, int len) => true;

        [MonoPInvokeCallback(typeof(GGPOFreeBufferCallback))]
        static void OnFreeBuffer(IntPtr buffer)
        {
            if (buffer == IntPtr.Zero) return;
            Marshal.FreeHGlobal(buffer);
            Interlocked.Decrement(ref s_outstandingBuffers);
        }

        [MonoPInvokeCallback(typeof(GGPOAdvanceFrameCallback))]
        static bool OnAdvanceFrame(int flags)
        {
            var s = s_current;
            return s != null && s.HandleAdvanceFrame();
        }

        [MonoPInvokeCallback(typeof(GGPOPredictInputCallback))]
        static bool OnPredictInput(int queue, int frame, int lastRecievedFrame, IntPtr prediction, int size)
        {
            var s = s_current;
            if (s == null || prediction == IntPtr.Zero || size < InputSize) return false;
            try
            {
                return s.HandlePredict(queue, frame, lastRecievedFrame, prediction);
            }
            catch (Exception e)
            {
                s.Fail(e);
            }
            return false;
        }

        [MonoPInvokeCallback(typeof(GGPOOnEventCallback))]
        static bool OnEvent(IntPtr info)
        {
            var s = s_current;
            if (s == null || info == IntPtr.Zero) return false;
            try
            {
                s.HandleEvent(Marshal.PtrToStructure<GGPOEvent>(info));
            }
            catch (Exception e)
            {
                s.Fail(e);
            }
            return true;
        }

        static void WriteState(IntPtr buffer, IntPtr len, byte[] data, int count)
        {
            IntPtr mem = Marshal.AllocHGlobal(count);
            try
            {
                Marshal.Copy(data, 0, mem, count);
                Marshal.WriteIntPtr(buffer, mem);
            }
            catch
            {
                Marshal.FreeHGlobal(mem);
                throw;
            }
            Interlocked.Increment(ref s_outstandingBuffers);
            Marshal.WriteInt32(len, count);
        }

        static void WriteDummyState(IntPtr buffer, IntPtr len, IntPtr checksum)
        {
            WriteState(buffer, len, new byte[1], 1);
            Marshal.WriteInt32(checksum, 0);
        }

        struct FrameRecord
        {
            public int Frame;
            public ushort P1, P2;
            public uint ChecksumAfter;
            public bool FinishedAfter;
        }

        const int RingSize = 64;
        const int RingMask = RingSize - 1;

        readonly IRollbackGame game;
        readonly FrameRecord[] ring = new FrameRecord[RingSize];
        readonly ushort[] syncBuffer = new ushort[NumPlayers];
        byte[] loadBuffer;

        protected IntPtr handle;
        int nativeDepth;
        int resimDepth;
        Exception callbackError;
        Exception fault;
        bool disposed;

        SessionStatus status = SessionStatus.Synchronizing;
        SessionStatus raisedStatus = SessionStatus.Synchronizing;
        int nextConfirm;
        bool finalConfirmed;
        ConfirmedFrame lastConfirmed;
        protected int rollbackCount;
        protected int lastRollbackFrames;
        int currentRollbackFrames;
        protected int waitFrames;

        protected GgpoSessionBase(IRollbackGame game)
        {
            this.game = game ?? throw new ArgumentNullException(nameof(game));
            if (game.Frame != 0) throw new ArgumentException("Game must start at frame 0.", nameof(game));
        }

        public IRollbackGame Game => game;
        public int Frame => game.Frame;
        public SessionStatus Status => status;
        public int ConfirmedFrameCount => nextConfirm;
        public ConfirmedFrame LastConfirmed => lastConfirmed;
        public bool IsDisposed => disposed;

        public GGPOErrorCode LastResult { get; protected set; }
        public int RollbackCount => rollbackCount;
        protected bool InResimulation => resimDepth > 0;

        public event FrameConfirmedHandler FrameConfirmed;
        public event Action<SessionStatus> StatusChanged;

        public abstract bool AdvanceFrame(ushort localP1Input, ushort localP2Input);

        public virtual void Poll()
        {
            if (!CanUseNative()) return;
            Idle();
        }

        public virtual SessionStats Stats
        {
            get
            {
                return new SessionStats()
                {
                    RollbackCount = rollbackCount,
                    LastRollbackFrames = lastRollbackFrames,
                    RecommendedWaitFrames = waitFrames,
                };
            }
        }

        public static ushort Sanitize(ushort raw)
        {
            const ushort simBits = (ushort)(InputBits.Up | InputBits.Down | InputBits.Left | InputBits.Right |
                                            InputBits.Punch | InputBits.Kick | InputBits.Super | InputBits.Parry);
            return InputUtil.SOCDClean((ushort)(raw & simBits));
        }

        protected GgpoSessionBase EnterNative()
        {
            var prev = s_current;
            s_current = this;
            nativeDepth++;
            return prev;
        }

        protected void ExitNative(GgpoSessionBase prev)
        {
            nativeDepth--;
            s_current = prev;
        }

        protected void AfterNative()
        {
            if (nativeDepth != 0) return;
            var e = callbackError;
            if (e != null)
            {
                callbackError = null;
                throw new InvalidOperationException("A GGPO callback failed: " + e.Message, e);
            }
            RaiseStatus();
        }

        protected bool CanUseNative() => !disposed & handle != IntPtr.Zero && fault == null;

        protected void ThrowIfUnusable()
        {
            if (disposed) throw new ObjectDisposedException(GetType().Name);
            if (fault != null) throw new InvalidOperationException("Session is in a faulted state.");
        }

        protected void Fail(Exception e)
        {
            if (fault == null) fault = e;
            if (callbackError == null) callbackError = e;
        }

        protected void Idle()
        {
            var prev = EnterNative();
            try { GgpoNative.ggpo_idle(handle, 0); }
            finally { ExitNative(prev); }
            AfterNative();
        }

        protected GGPOErrorCode AddLocalInput(int playerHandle, ushort input)
        {
            var prev = EnterNative();
            GGPOErrorCode result;
            try { result = GgpoNative.ggpo_add_local_input(handle, playerHandle, ref input, InputSize); }
            finally { ExitNative(prev); }
            AfterNative();
            if (result != GGPOErrorCode.GGPO_OK) LastResult = result;
            return result;
        }

        protected void SyncStepAdvance()
        {
            var prev = EnterNative();
            try { SyncStepAdvanceNative(); }
            finally { ExitNative(prev); }
            AfterNative();
        }

        void SyncStepAdvanceNative()
        {
            var r = GgpoNative.ggpo_synchronize_input(handle, syncBuffer, NumPlayers * InputSize, out _);
            if (r != GGPOErrorCode.GGPO_OK)
            {
                Fail(new InvalidOperationException("Failed to synchronize input: " + r));
                syncBuffer[0] = 0; syncBuffer[1] = 0;
            }

            try { StepAndRecord(syncBuffer[0], syncBuffer[1]); }
            catch (Exception e) { Fail(e); }
            GgpoNative.ggpo_advance_frame(handle);
        }

        void StepAndRecord(ushort p1, ushort p2)
        {
            int f = game.Frame;
            if (!finalConfirmed && f - nextConfirm >= RingSize)
            {
                throw new InvalidOperationException("Failed to confirm input within ring size.");
            }
            if (predictor != null) history.Record(f, predictRemote == 0 ? p1 : p2, Situation(predictRemote));
            game.Step(p1, p2);
            ring[f & RingMask] = new FrameRecord { Frame = f, P1 = p1, P2 = p2, ChecksumAfter = game.Checksum(), FinishedAfter = game.IsFinished };
        }

        IInputPredictor predictor;
        int predictRemote = -1;
        RemoteHistory history;
        int predictedFrames;

        public GGPOErrorCode SetInputPredictor(IInputPredictor predictor, int remotePlayer)
        {
            ThrowIfUnusable();
            if (predictor != null && (remotePlayer < 0 || remotePlayer >= NumPlayers)) throw new ArgumentOutOfRangeException(nameof(remotePlayer));
            if (handle == IntPtr.Zero) throw new InvalidOperationException("Session is not initialized.");
            if (game.Frame != 0) throw new InvalidOperationException("Cannot set input predictor after the game has started.");
            predictor?.BeginMatch();
            this.predictor = predictor;
            this.predictRemote = predictor == null ? -1 : remotePlayer;
            this.history = predictor == null ? null : new RemoteHistory();
            this.predictedFrames = 0;
            if (predictor != null && s_predictInputPtr == IntPtr.Zero) s_predictInputPtr = Marshal.GetFunctionPointerForDelegate(s_predictInput);
            var r = GgpoNative.ggpo_set_input_predictor(handle, predictor == null ? IntPtr.Zero : s_predictInputPtr);
            if (r != GGPOErrorCode.GGPO_OK) { LastResult = r; predictor = null; predictRemote = -1; history = null; }
            return r;
        }

        public IInputPredictor InputPredictor => predictor;

        public int PredictedFrames => predictedFrames;

        int Situation(int player) => game is IPredictionGame pg ? pg.SituationOf(player) : 0;

        bool HandlePredict(int queue, int frame, int lastRecievedFrame, IntPtr prediction)
        {
            if (predictor == null || queue != predictRemote) return false;
            if (frame != game.Frame) throw new InvalidOperationException("Prediction frame does not match current game frame.");
            history.Begin(lastRecievedFrame, frame, Situation(predictRemote));
            ushort guess = Sanitize(predictor.Predict(history, frame));
            predictedFrames++;
            Marshal.WriteInt16(prediction, unchecked((short)guess));
            return true;
        }

        sealed class RemoteHistory : IRemoteHistory
        {
            const int Size = 256;
            const int Mask = Size - 1;
            readonly int[] frames = new int[Size];
            readonly ushort[] inputs = new ushort[Size];
            readonly int[] situations = new int[Size];
            int lastRecieved = -1, current = -1, CurrentSituation;

            public RemoteHistory()
            {
                for (int i = 0; i < Size; i++) frames[i] = -1;
            }

            public void Record(int frame, ushort input, int situation)
            {
                frames[frame & Mask] = frame;
                inputs[frame & Mask] = input;
                situations[frame & Mask] = situation;
            }

            public void Begin(int lastRecievedFrame, int frame, int situation)
            {
                lastRecieved = lastRecievedFrame;
                current = frame;
                CurrentSituation = situation;
            }

            public int LastConfirmed => lastRecieved;

            public ushort Confirmed(int frame)
            {
                if (frame < 0 || frame > lastRecieved || frames[frame & Mask] != frame) throw new InvalidOperationException("Frame not confirmed.");
                return inputs[frame & Mask];
            }

            public int SituationBefore(int frame)
            {
                if (frame == current) return CurrentSituation;
                if (frame < 0 || frame > current || frames[frame & Mask] != frame) throw new InvalidOperationException("Situation before not available for the given frame.");
                return situations[frame & Mask];
            }
        }

        protected GGPOErrorCode CheckStart(GGPOErrorCode r, string s)
        {
            if (r != GGPOErrorCode.GGPO_OK) throw new InvalidOperationException($"Failed to start GGPO session: {s}");
            return r;
        }

        bool HandleSave(IntPtr buffer, IntPtr len, IntPtr checksum, int frame)
        {
            byte[] data;
            try
            {
                data = game.SaveState();
                if (data == null || data.Length == 0) throw new InvalidOperationException("Failed to save game state.");
            }
            catch (Exception ex)
            {
                Fail(ex);
                WriteDummyState(buffer, len, checksum);
                return false;
            }

            WriteState(buffer, len, data, data.Length);
            uint cs = StateHash.Fnv1a(data);
            if (frame != game.Frame) Fail(new InvalidOperationException("Frame mismatch during save."));
            try { cs = OnStateSaved(frame, cs); }
            catch (Exception ex) { Fail(ex); }
            Marshal.WriteInt32(checksum, unchecked((int)cs));
            return true;
        }

        protected virtual uint OnStateSaved(int frame, uint checksum) => checksum;

        bool HandleLoad(IntPtr buffer, int len)
        {
            try
            {
                if (buffer == IntPtr.Zero || len <= 0) throw new InvalidOperationException("Invalid buffer or length.");
                if (loadBuffer == null || loadBuffer.Length != len) loadBuffer = new byte[len];
                Marshal.Copy(buffer, loadBuffer, 0, len);
                game.LoadState(loadBuffer);
                rollbackCount++;
                currentRollbackFrames = 0;
                lastRollbackFrames = 0;
                return true;
            }
            catch (Exception ex)
            {
                Fail(ex);
                return false;
            }
        }

        bool HandleAdvanceFrame()
        {
            resimDepth++;
            try
            {
                SyncStepAdvanceNative();
                lastRollbackFrames = ++currentRollbackFrames;
                return true;
            }
            catch (Exception ex)
            {
                Fail(ex);
                return false;
            }
            finally
            {
                resimDepth--;
            }
        }

        protected virtual void HandleEvent(GGPOEvent ev)
        {
            switch (ev.code)
            {
                case GGPOEventCode.GGPO_EVENTCODE_RUNNING:
                    SetStatus(SessionStatus.Running);
                    break;
                case GGPOEventCode.GGPO_EVENTCODE_CONNECTION_INTERRUPTED:
                    if (status == SessionStatus.Running) SetStatus(SessionStatus.Interrupted);
                    break;
                case GGPOEventCode.GGPO_EVENTCODE_CONNECTION_RESUMED:
                    if (status == SessionStatus.Interrupted) SetStatus(SessionStatus.Running);
                    break;
                case GGPOEventCode.GGPO_EVENTCODE_DISCONNECTED_FROM_PEER:
                    SetStatus(SessionStatus.Disconnected);
                    break;
                case GGPOEventCode.GGPO_EVENTCODE_TIMESYNC:
                    waitFrames = Math.Max(0, ev.frames_ahead);
                    break;
            }

        }

        protected static bool IsTerminal(SessionStatus status) => status == SessionStatus.Disconnected || status == SessionStatus.Desynced || status == SessionStatus.Finished;

        protected void SetStatus(SessionStatus newStatus)
        {
            if (status == newStatus || IsTerminal(status)) return;
            status = newStatus;
            if (nativeDepth == 0) RaiseStatus();
        }

        void RaiseStatus()
        {
            while (raisedStatus != status)
            {
                raisedStatus = status;
                StatusChanged?.Invoke(status);
            }
        }

        protected void ConfirmThrough(int lastFinalFrame)
        {
            int simulated = game.Frame - 1;
            if (lastFinalFrame > simulated) lastFinalFrame = simulated;
            while (!finalConfirmed && nextConfirm <= lastFinalFrame)
            {
                var r = ring[nextConfirm & RingMask];
                if (r.Frame != nextConfirm) throw new InvalidOperationException($"Expected frame {nextConfirm}, but found {r.Frame}");
                lastConfirmed = new ConfirmedFrame(r.Frame, r.P1, r.P2, r.ChecksumAfter);
                nextConfirm++;
                if (r.FinishedAfter) finalConfirmed = true;
                FrameConfirmed?.Invoke(r.Frame, r.P1, r.P2, r.ChecksumAfter);
                if (finalConfirmed) SetStatus(SessionStatus.Finished);
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            if (nativeDepth > 0) throw new InvalidOperationException("Cannot dispose while native depth is greater than 0");
            disposed = true;
            DisposeChildren();
            if (handle != IntPtr.Zero)
            {
                var h = handle;
                handle = IntPtr.Zero;
                var prev = s_current;
                s_current = this;
                nativeDepth++;
                try { GgpoNative.ggpo_close_session(h); }
                finally
                {
                    nativeDepth--;
                    s_current = prev;
                    callbackError = null;
                }
            }
        }
        protected virtual void DisposeChildren() { }
    }
}