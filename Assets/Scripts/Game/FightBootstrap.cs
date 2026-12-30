//FightBootstrap.cs


using System;
using System.IO;
using DFIR.Core.AI;
using DFIR.Core.Prediction;
using DFIR.Core.Replay;
using DFIR.Core.Sim;
using DFIR.Netcode;
using DFIR.Game;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.InputSystem;

public class FightBootstrap : MonoBehaviour
{
    [Header("Used when this scene is played directly (no menu / command line)")]
    public FightMode defaultMode = FightMode.LocalVersus;
    [Tooltip("Replay file to play when defaultMode is Replay.")]
    public string replayPath = "";

    [Header("Netplay (GGPO peer-to-peer)")]
    [Tooltip("1 = I am player 1, 2 = I am player 2. The other PC must use the other number.")]
    [Range(1, 2)] public int netLocalPlayer = 1;
    public int netLocalPort = 7000;
    public string netRemoteHost = "127.0.0.1";
    public int netRemotePort = 7001;
    [Range(0, 8)] public int netFrameDelay = 2;

    [Header("Sync test")]
    [Range(1, 8)] public int syncTestDistance = 2;

    [Header("Debug")]
    public bool showHitboxes;

    [Header("Scenes")]
    public string mainMenuScene = "MainMenu";
    public string characterSelectScene = "CharacterSelect";
    public string replaysScene = "Replays";
    public string onlineScene = "Online";

    const double TickSeconds = 1.0 / SimConstants.FramesPerSecond;
    const int MaxCatchUpTicks = 4;
    const int FastForwardBudgetMs = 15;
    const float NetplayGraceSeconds = 2f;
    static readonly int[] FastSpeeds = { 1, 4, 16 };

    enum Phase { Playing, Interlude, Results, Error }

    FightMode mode;
    Phase phase;
    FightGame game;
    ISession session;
    ReplayPlayback replay;
    readonly ReplayRecorder recorder = new ReplayRecorder();
    long recordingTicks;
    bool replaySaved;
    bool sessionFailed;

    string replayNote = "";

    FightView view;
    FightHud hud;
    MenuList pauseMenu, resultsMenu;
    readonly PlayerInputSampler input = new PlayerInputSampler();
    readonly IFighterAI[] ais = new IFighterAI[2];

    int matchIndex, matchCount = 1;
    readonly int[] seriesWins = new int[3];

    float nextMatchAt;
    int fastIndex;

    double accumulator;
    bool paused;
    NetStatsLog netStats;
    float resultsTime;

    NetplayLaunch net = NetplayLaunch.Default;
    string resultsHeadline = "";
    string errorText;
    void Awake()
    {
        Time.timeScale = 1f;
        Application.runInBackground = true;

        if (!FightLaunch.HasPending && !FightLaunch.TryReadCommandLine(out string cmdError))
        {
            if (cmdError != null) Debug.LogWarning("[Fight] " + cmdError);
            ApplyInspectorDefaults();
        }
        mode = FightLaunch.Mode;
        net = FightLaunch.Net;
        FightLaunch.Consume();

        Camera cam = Camera.main;
        if (cam == null)
        {
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            cam = camGo.AddComponent<Camera>();
        }

        UiKit.EnsureEventSystem();
        view = new FightView(transform, cam) { ShowHitboxes = showHitboxes };

        bool local = mode == FightMode.LocalVersus || mode == FightMode.SyncTest;
        matchCount = local ? Mathf.Max(1, FightLaunch.MatchCount) : 1;
        hud = new FightHud(transform, PlayerLabel(0), PlayerLabel(1)) { Training = mode == FightMode.Training };
        pauseMenu = new MenuList(hud.Canvas.transform, "PauseMenu");
        resultsMenu = new MenuList(hud.Canvas.transform, "ResultsMenu");

        if (mode == FightMode.Replay) StartReplay(FightLaunch.ReplayPath);
        else StartSeries();
    }

    string PlayerLabel(int p)
    {
        string name = "PLAYER " + (p + 1);
        if (mode == FightMode.Netplay) return net.LocalPlayer == p ? name + " (YOU)" : name;
        if (mode == FightMode.Replay) return name;
        if (mode == FightMode.Training) return p == 0 ? name : "DUMMY";
        var setup = FightLaunch.Players[p];
        return setup.IsHuman ? name : name + " (" + setup.Ai.ToUpperInvariant() + ")";
    }
    void StartSeries()
    {
        matchIndex = 0;
        Array.Clear(seriesWins, 0, seriesWins.Length);
        StartMatch();
    }

    void ApplyInspectorDefaults()
    {
        switch (defaultMode)
        {
            case FightMode.Replay: FightLaunch.StartReplay(replayPath); break;
            case FightMode.Netplay: FightLaunch.StartNetplay(netLocalPlayer - 1, netLocalPort, netRemoteHost, netRemotePort, netFrameDelay); break;
            case FightMode.SyncTest: FightLaunch.StartSyncTest(syncTestDistance); break;
            case FightMode.Training: FightLaunch.StartTraining(); break;
            default: FightLaunch.StartLocalVersus(); break;
        }
    }

    void StartMatch()
    {
        DisposeSession();
        phase = Phase.Playing;
        paused = false;
        accumulator = 0;
        replaySaved = false;
        sessionFailed = false;
        replayNote = "";
        resultsMenu.Show(false);
        pauseMenu.Show(false);
        hud.SetDimmed(false);
        hud.HideAnnouncer(false);
        hud.SetStatus("", Color.white);
        hud.SetPanel("", Color.white);
        ClearEffects();
        input.NetplayMode = mode == FightMode.Netplay;
        input.NetplayLocalPlayer = net.LocalPlayer;
        input.SuppressHeld();

        if (mode == FightMode.Training)
        {
            StartTraining();
            return;
        }
        MatchSettings settings;
        if (mode == FightMode.Netplay) settings = net.Settings != null ? net.Settings.Clone() : new MatchSettings();
        else
        {
            var p1 = FightLaunch.Players[0];
            var p2 = FightLaunch.Players[1];
            settings = new MatchSettings(matchIndex + 1, Characters.IsValid(p1.Character) ? p1.Character : 0,
                                         Characters.IsValid(p2.Character) ? p2.Character : 0);
            for (int p = 0; p < 2; p++)
            {
                var setup = FightLaunch.Players[p];
                input.Devices[p] = setup.Device;
                ais[p] = setup.IsHuman ? null : AiRegistry.Create(setup.Ai);
                ais[p]?.Reset(p, settings.Seed);
            }
        }
        game = FightGame.Create(settings);
        try
        {
            switch (mode)
            {
                case FightMode.Netplay:
                    session = GgpoSession.CreateNetplay(game, net.LocalPlayer, net.LocalPort,
                                                        net.RemoteHost, net.RemotePort, net.FrameDelay);
                    SetUpPrediction((GgpoSession)session, settings);
                    break;
                case FightMode.SyncTest:
                    session = GgpoSyncTestSession.Create(game, FightLaunch.SyncTestDistance);
                    break;
                default:
                    session = GgpoSession.CreateLocal(game);
                    break;
            }
        }
        catch (Exception e)
        {
            ShowError("COULD NOT START GGPO SESSION\n" + e.Message.ToUpperInvariant());
            Debug.LogException(e);
            return;
        }

        recordingTicks = DateTime.UtcNow.Ticks;
        netStats = mode == FightMode.Netplay ? new NetStatsLog("# " + ModeLabel() + " | you are P" + (net.LocalPlayer + 1)) : null;
        recorder.Begin(FightGame.Fingerprint, settings.ToBytes(), recordingTicks, PlayerLabel(0), PlayerLabel(1), FightGame.DFIRVersion);
        session.FrameConfirmed += recorder.RecordFrame;
        session.StatusChanged += OnStatusChanged;
    }

    void StartTraining()
    {
        var you = FightLaunch.TrainingPlayer;
        var settings = new MatchSettings(1, Characters.IsValid(you.Character) ? you.Character : 0, FightLaunch.TrainingDummy,
                                         startMeter: SimConstants.MaxMeter)
        { Training = true };
        input.Devices[0] = you.Device;
        ais[0] = ais[1] = null;
        game = FightGame.Create(settings);
    }

    void UpdateTraining()
    {
        if (MenuNav.PausePressed()) SetPaused(!paused);
        if (paused)
        {
            pauseMenu.Tick();
            Render();
            return;
        }
        if (ResetPressed()) ResetTraining();

        int speed = FastSpeeds[fastIndex];
        accumulator += Time.unscaledDeltaTime * speed;
        if (accumulator > MaxCatchUpTicks * speed * TickSeconds) accumulator = MaxCatchUpTicks * speed * TickSeconds;
        while (accumulator >= TickSeconds)
        {
            accumulator -= TickSeconds;
            game.Step(input.Sample(0), 0);
            input.ClearLatched();
        }
        hud.SetInfo("TRAINING   P1: " + PlayerSetup.DeviceLabel(FightLaunch.TrainingPlayer.Device) +
                    "   DUMMY: " + Characters.Get(FightLaunch.TrainingDummy).Name +
                    "     R / SELECT: RESET TO MIDDLE   ESC: PAUSE   F1: HITBOXES   F2: SPEED x" + FastSpeeds[fastIndex]);
        Render();
    }

    void ClearEffects()
    {
        view.ClearEffects();
        hud.SnapTrails();
    }

    void ResetTraining()
    {
        game.ResetTraining();
        ClearEffects();
        input.SuppressHeld();
        accumulator = 0;
    }

    static bool ResetPressed()
    {
        var kb = Keyboard.current;
        if (kb != null && kb.rKey.wasPressedThisFrame) return true;
        var pads = Gamepad.all;
        for (int i = 0; i < pads.Count; i++)
            if (pads[i].selectButton.wasPressedThisFrame) return true;
        return false;
    }

    ProfileStore profiles;
    ProfileStore Profiles => profiles ?? (profiles = new ProfileStore(Path.Combine(Application.persistentDataPath, "Profiles")));
    string predictionNote = "";

    void SetUpPrediction(GgpoSession s, MatchSettings settings)
    {
        predictionNote = "";
        var Type = net.Prediction;
        if (Type == PredictorType.Standard) return;
        try
        {
            int remote = 1 - net.LocalPlayer;
            int character = remote == 0 ? settings.P1Character : settings.P2Character;
            var player = Type == PredictorType.Player || Type == PredictorType.PlayerCharacter ? Profiles.LoadPlayer(net.Opponent, character) : null;
            var characterProfile = Type != PredictorType.Player ? Profiles.LoadCharacter(character) : null;
            var r = s.SetInputPredictor(InputPredictors.Create(Type, player, characterProfile), remote);
            if (r != GGPOErrorCode.GGPO_OK) throw new InvalidOperationException("ggpo_set_input_predictor: " + r);
            predictionNote = "PREDICTION " + InputPredictors.Name(Type) +
                             (ProfileStore.CleanName(net.Opponent).Length > 0 ? " VS " + ProfileStore.CleanName(net.Opponent) : "") +
                             (player != null ? $" ({player.Streams} MATCHES)" : " (NEW)");
            Debug.Log("[Fight] " + predictionNote);
        }
        catch (Exception e)
        {
            predictionNote = "PREDICTION STANDARD (PROFILE ERROR)";
            Debug.LogException(e);
        }
    }

    static string PingText(int ms) => NetStatsLog.ValidPing(ms) ? ms + " MS" : "-- MS";

    void LearnFromMatch(ReplayData data)
    {
        if (mode != FightMode.Netplay) return;
        try
        {
            if (Profiles.AddReplay(net.Opponent, data, 1 - net.LocalPlayer))
                Debug.Log("[Fight] Profiles updated in " + Profiles.Directory);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
    }

    void StartReplay(string path)
    {
        ReplayData data;
        try
        {
            data = ReplayFile.Load(path);
        }
        catch (Exception e)
        {
            ShowError("COULD NOT LOAD REPLAY\n" + e.Message.ToUpperInvariant());
            return;
        }
        if (!SimFingerprint.CanPlay(data.Header))
        {
            ShowError($"THIS REPLAY WAS RECORDED WITH GAME VERSION {data.Header.GameVersion}, WHOSE GAMEPLAY\nDIFFERS FROM THIS BUILD (VERSION {FightGame.DFIRVersion})");
            return;
        }
        replay = new ReplayPlayback(new ReplayPlayer(data, bytes => FightGame.Create(MatchSettings.FromBytes(bytes))));
        phase = Phase.Playing;
    }

    void Update()
    {
        input.Update();
        var kb = Keyboard.current;
        if (kb != null && kb.f1Key.wasPressedThisFrame) view.ShowHitboxes = !view.ShowHitboxes;
        if (kb != null && kb.f2Key.wasPressedThisFrame && mode != FightMode.Netplay && mode != FightMode.Replay)
            fastIndex = (fastIndex + 1) % FastSpeeds.Length;

        if (phase == Phase.Error)
        {
            if (MenuNav.ConfirmPressed() || MenuNav.BackPressed()) LeaveFight();
            return;
        }

        if (mode == FightMode.Replay)
        {
            UpdateReplay();
            return;
        }
        if (mode == FightMode.Training)
        {
            if (game != null) UpdateTraining();
            return;
        }

        if (session == null) return;
        if (!sessionFailed)
        {
            try { session.Poll(); }
            catch (Exception e) { SessionFailed(e); }
        }

        if (phase == Phase.Results)
        {
            if (mode == FightMode.Netplay && !sessionFailed && Time.unscaledTime - resultsTime < NetplayGraceSeconds && session.Status == SessionStatus.Finished)
            {
                accumulator = Math.Min(accumulator + Time.unscaledDeltaTime, MaxCatchUpTicks * TickSeconds);
                while (accumulator >= TickSeconds && !sessionFailed)
                {
                    accumulator -= TickSeconds;
                    try { session.AdvanceFrame(0, 0); }
                    catch (Exception e) { SessionFailed(e); }
                }
            }
            resultsMenu.Tick();
            Render();
            return;
        }

        if (phase == Phase.Interlude)
        {
            if (MenuNav.PausePressed()) ShowResults(SeriesHeadline(true));
            else if (Time.unscaledTime >= nextMatchAt)
            {
                matchIndex++;
                StartMatch();
            }
            Render();
            return;
        }

        if (mode != FightMode.Netplay && MenuNav.PausePressed()) SetPaused(!paused);
        if (paused)
        {
            pauseMenu.Tick();
            Render();
            return;
        }

        int speed = mode == FightMode.Netplay ? 1 : FastSpeeds[fastIndex];
        accumulator += Time.unscaledDeltaTime * speed;
        if (accumulator > MaxCatchUpTicks * speed * TickSeconds) accumulator = MaxCatchUpTicks * speed * TickSeconds;
        long frameStart = System.Diagnostics.Stopwatch.GetTimestamp();
        while (accumulator >= TickSeconds && phase == Phase.Playing)
        {
            if (speed > 1 && (System.Diagnostics.Stopwatch.GetTimestamp() - frameStart) * 1000 >= FastForwardBudgetMs * System.Diagnostics.Stopwatch.Frequency) { accumulator = 0; break; }
            accumulator -= TickSeconds;
            ushort p1 = input.Sample(0);
            ushort p2 = input.Sample(1);
            try
            {
                if (ais[0] != null) p1 = ais[0].Decide(game.State);
                if (ais[1] != null) p2 = ais[1].Decide(game.State);
                if (session.AdvanceFrame(p1, p2)) input.ClearLatched();
            }
            catch (Exception e)
            {
                SessionFailed(e);
                break;
            }
            netStats?.Sample(game.Frame, session);
            CheckSessionEnd();
        }

        UpdateStatusText();
        Render();
    }
    void Render()
    {
        var g = mode == FightMode.Replay ? replay?.Game : game;
        if (g == null) return;
        bool frozen = mode == FightMode.Replay ? replay != null && replay.Paused : paused;
        float dt = frozen ? 0f : Time.unscaledDeltaTime;
        view.Render(g.State, dt);
        hud.Render(g.State, dt);
    }
    void SessionFailed(Exception e)
    {
        sessionFailed = true;
        Debug.LogException(e);
        if (phase == Phase.Results) return;
        if (!replaySaved) SaveReplay(false);
        ShowResults("MATCH STOPPED BY AN ERROR\n" + e.Message.ToUpperInvariant());
    }

    void CheckSessionEnd()
    {
        switch (session.Status)
        {
            case SessionStatus.Finished:
                if (!replaySaved)
                {
                    SaveReplay(true);
                    var w = game.State.MatchWinner;
                    seriesWins[w == Outcome.P1 ? 0 : w == Outcome.P2 ? 1 : 2]++;
                }
                if (matchIndex + 1 < matchCount) BeginInterlude();
                else ShowResults(SeriesHeadline(false));
                break;
            case SessionStatus.Disconnected:
                if (!replaySaved) SaveReplay(false);
                ShowResults("OPPONENT DISCONNECTED");
                break;
            case SessionStatus.Desynced:
                if (!replaySaved) SaveReplay(false);
                var st = session as GgpoSyncTestSession;
                ShowResults("DESYNC DETECTED" + (st != null ? " AT FRAME " + st.FirstDesyncFrame : ""));
                break;
        }
    }

    string MatchHeadline() =>
        FightHud.WinnerText(game.State.MatchWinner) + "  " + game.State.RoundWins[0] + " - " + game.State.RoundWins[1];

    string SeriesHeadline(bool stoppedEarly)
    {
        if (matchCount == 1) return MatchHeadline();
        int played = seriesWins[0] + seriesWins[1] + seriesWins[2];
        return (stoppedEarly ? $"SERIES STOPPED AFTER {played} OF {matchCount}" : $"SERIES OF {matchCount} COMPLETE") +
               $"\nPLAYER 1: {seriesWins[0]} WINS     PLAYER 2: {seriesWins[1]} WINS     DRAWS: {seriesWins[2]}" +
               "\nLAST MATCH: " + MatchHeadline();
    }

    void BeginInterlude()
    {
        phase = Phase.Interlude;
        bool aiOnly = ais[0] != null && ais[1] != null;
        nextMatchAt = Time.unscaledTime + (aiOnly || fastIndex > 0 ? 1f : 3f);
        hud.SetPanel($"MATCH {matchIndex + 1} OF {matchCount}: {MatchHeadline()}\n" +
                      $"P1 {seriesWins[0]}  -  P2 {seriesWins[1]}  -  DRAWS {seriesWins[2]}\nNEXT MATCH STARTING...   (ESC TO STOP)", UiKit.Gold);
    }

    void OnStatusChanged(SessionStatus status)
    {
        if (status == SessionStatus.Running) hud.SetStatus("", Color.white);
    }

    void UpdateStatusText()
    {
        var stats = session.Stats;
        switch (mode)
        {
            case FightMode.Netplay:
                if (session.Status == SessionStatus.Synchronizing)
                    hud.SetStatus($"CONNECTING TO {net.RemoteHost}:{net.RemotePort}...", Color.white);
                else if (session.Status == SessionStatus.Interrupted)
                    hud.SetStatus("CONNECTION INTERRUPTED", new Color(1f, 0.5f, 0.3f));
                else if (session.Status == SessionStatus.Running)
                    hud.SetStatus("", Color.white);
                hud.SetInfo($"GGPO NETPLAY   YOU ARE P{net.LocalPlayer + 1}   PING {PingText(stats.PingMs)}   DELAY {net.FrameDelay}   " +
                            $"ROLLBACKS {stats.RollbackCount}   FRAMES BEHIND {stats.LocalFramesBehind}");
                break;
            case FightMode.SyncTest:
                var st = (GgpoSyncTestSession)session;
                hud.SetInfo($"GGPO SYNC TEST   CHECK DISTANCE {st.CheckDistance}   VERIFIED {st.VerifiedFrames} FRAMES   ROLLBACKS {stats.RollbackCount}   " +
                            (matchCount > 1 ? $"MATCH {matchIndex + 1}/{matchCount}   " : "") + $"ESC: PAUSE   F2: SPEED x{FastSpeeds[fastIndex]}");
                break;
            default:
                hud.SetInfo(LocalInfo());
                break;
        }
    }

    string LocalInfo()
    {
        var sb = new System.Text.StringBuilder();
        for (int p = 0; p < 2; p++)
        {
            var setup = FightLaunch.Players[p];
            sb.Append('P').Append(p + 1).Append(": ").Append(setup.IsHuman ? PlayerSetup.DeviceLabel(setup.Device) : setup.Ai.ToUpperInvariant()).Append("     ");
        }
        if (matchCount > 1) sb.Append("MATCH ").Append(matchIndex + 1).Append('/').Append(matchCount).Append("     ");
        sb.Append("ESC: PAUSE   F1: HITBOXES   F2: SPEED x").Append(FastSpeeds[fastIndex]);
        return sb.ToString();
    }

    void UpdateReplay()
    {
        if (replay == null) return;
        if (!replay.Update(Time.unscaledDeltaTime, hud, ClearEffects))
        {
            LoadScene(replaysScene);
            return;
        }
        Render();
    }

    void SetPaused(bool value)
    {
        paused = value;
        hud.SetDimmed(paused);
        hud.HideAnnouncer(paused);
        if (paused && mode == FightMode.Training)
        {
            pauseMenu.SetOptions(60f,
                ("RESUME", () => SetPaused(false)),
                ("RESET TO MIDDLE", () => { SetPaused(false); ResetTraining(); }
            ),
                ("CHARACTER SELECT", () => { FightLaunch.SelectForTraining = true; LoadScene(characterSelectScene); }
            ),
                ("MAIN MENU", LeaveFight));
        }
        else if (paused)
        {
            pauseMenu.SetOptions(60f,
                ("RESUME", () => SetPaused(false)),
                (matchCount > 1 ? "RESTART SERIES" : "RESTART MATCH", () => { SetPaused(false); StartSeries(); }
            ),
                ("CHARACTER SELECT", () => { FightLaunch.SelectForTraining = false; LoadScene(characterSelectScene); }
            ),
                ("MAIN MENU", LeaveFight));
        }
        pauseMenu.Show(paused);
        input.SuppressHeld();
        accumulator = 0;
    }

    void ShowResults(string headline)
    {
        if (phase == Phase.Results) return;
        phase = Phase.Results;
        resultsTime = Time.unscaledTime;
        hud.SetDimmed(true);
        hud.HideAnnouncer(true);
        hud.SetStatus("", Color.white);

        resultsHeadline = headline;
        ShowResultsMenu();
    }

    void ShowResultsMenu()
    {
        hud.SetPanel(resultsHeadline + RoundSummary() + (replayNote.Length > 0 ? "\n" + replayNote : ""), UiKit.Gold);

        if (mode == FightMode.Netplay && net.FromLobby)
            resultsMenu.SetOptions(-160f, ("ONLINE", LeaveFight), ("MAIN MENU", () => LoadScene(mainMenuScene)));
        else if (mode == FightMode.Netplay)
            resultsMenu.SetOptions(-160f, ("MAIN MENU", LeaveFight));
        else
            resultsMenu.SetOptions(-160f, (mode == FightMode.SyncTest ? "RUN AGAIN" : "REMATCH", StartSeries),
                                   ("CHARACTER SELECT", () => { FightLaunch.SelectForTraining = false; LoadScene(characterSelectScene); }
            ),
                                   ("MAIN MENU", LeaveFight));
        resultsMenu.Show(true);
    }

    string RoundSummary()
    {
        var s = game.State;
        var sb = new System.Text.StringBuilder("\n");
        for (int r = 0; r < SimConstants.RoundsPerMatch; r++)
        {
            if (r > 0) sb.Append("     ");
            string res = s.RoundWinners[r] == Outcome.P1 ? "P1" : s.RoundWinners[r] == Outcome.P2 ? "P2" : s.RoundWinners[r] == Outcome.Draw ? "DRAW" : "-";
            string why = s.RoundCause[r] == RoundEndCause.KO ? " K.O." : s.RoundCause[r] == RoundEndCause.DoubleKO ? " DOUBLE K.O." : s.RoundCause[r] == RoundEndCause.Timeout ? " TIME" : "";
            sb.Append("R").Append(r + 1).Append(": ").Append(res).Append(why);
        }
        return sb.ToString();
    }

    void ShowError(string text)
    {
        phase = Phase.Error;
        errorText = text;
        hud.SetDimmed(true);
        hud.HideAnnouncer(true);
        hud.SetStatus("", Color.white);
        hud.SetPanel(errorText + "\n\nPRESS ENTER TO GO BACK", new Color(1f, 0.4f, 0.35f));
    }

    void SaveReplay(bool complete)
    {
        replaySaved = true;
        if (!recorder.IsRecording || recorder.FrameCount == 0) return;
        try
        {
            var s = game.State;
            byte result = complete ? ResultCode(s.MatchWinner) : ReplayResult.None;
            string summary = (complete ? FightHud.WinnerText(s.MatchWinner) + " " + s.RoundWins[0] + "-" + s.RoundWins[1] : "INCOMPLETE")
                             + " | " + ModeLabel();
            ReplayData data = recorder.Finish(result, summary);
            string path = ReplayPath();
            ReplayFile.Save(data, path);
            LearnFromMatch(data);
            netStats?.SaveNextTo(path);
            replayNote = "REPLAY SAVED";
            Debug.Log("[Fight] Replay saved: " + path);
        }
        catch (Exception e)
        {
            replayNote = "REPLAY COULD NOT BE SAVED";
            Debug.LogException(e);
        }
    }
    string ReplayPath()
    {
        string dir = ReplayDirectory;
        if (mode != FightMode.Netplay) return ReplayNaming.UniquePath(dir, recordingTicks);

        string stem = Path.GetFileNameWithoutExtension(ReplayNaming.FileNameFromTicks(recordingTicks)) + "_p" + (net.LocalPlayer + 1);
        string path = Path.Combine(dir, stem + ReplayFile.Extension);
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(dir, stem + "_" + n + ReplayFile.Extension);
        return path;
    }

    static byte ResultCode(Outcome o)
    {
        switch (o)
        {
            case Outcome.P1: return ReplayResult.P1;
            case Outcome.P2: return ReplayResult.P2;
            case Outcome.Draw: return ReplayResult.Draw;
            default: return ReplayResult.None;
        }
    }

    string ModeLabel()
    {
        switch (mode)
        {
            case FightMode.Netplay: return "NETPLAY " + net.Description + (predictionNote.Length > 0 ? " | " + predictionNote : "");
            case FightMode.SyncTest: return "SYNC TEST";
            default: return "LOCAL";
        }
    }

    public static string ReplayDirectory => Path.Combine(Application.persistentDataPath, "Replays");

    void LeaveFight()
    {
        LoadScene(mode == FightMode.Replay ? replaysScene
                  : mode == FightMode.Netplay && net.FromLobby ? onlineScene
                  : mainMenuScene);
    }

    void LoadScene(string sceneName)
    {
        DisposeSession();
        if (!Application.CanStreamedLevelBeLoaded(sceneName))
        {
            Debug.LogError($"[Fight] Scene '{sceneName}' is not in the build settings.");
            ShowError($"SCENE '{sceneName.ToUpperInvariant()}' IS NOT IN THE BUILD SETTINGS");
            return;
        }
        SceneManager.LoadScene(sceneName);
    }
    void DisposeSession()
    {
        for (int p = 0; p < ais.Length; p++)
        {
            (ais[p] as IDisposable)?.Dispose();
            ais[p] = null;
        }
        if (session == null) return;
        session.FrameConfirmed -= recorder.RecordFrame;
        session.StatusChanged -= OnStatusChanged;
        session.Dispose();
        session = null;
    }

    void OnDestroy()
    {
        DisposeSession();
        view?.Destroy();
    }

    void OnApplicationQuit() => DisposeSession();
}


