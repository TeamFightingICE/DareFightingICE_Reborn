// OnlineLobby.cs

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DFIR.Core.Sim;
using DFIR.Game;
using DFIR.Netcode;
using DFIR.Netcode.Relay;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.InputSystem;

public class OnlineLobby : MonoBehaviour
{
    public string fightSceneName = "Fight";
    public string mainMenuScene = "MainMenu";

    const float RowSpacing = 46f, TopY = 340f;
    const float LabelX = -400f, ValueX = 230f, ButtonX = 0f;
    const float LowestRowBottom = -275f;
    const int DefaultPort = 7000;
    const int MaxFrameDelay = 6;

    const string PrefCharacter = "DFIR.Online.Character", PrefDelay = "DFIR.Online.FrameDelay",
                 PrefPort = "DFIR.Online.Port", PrefAddress = "DFIR.Online.Address",
                 PrefMode = "DFIR.Online.Mode", PrefServer = "DFIR.Online.Server",
                 PrefRoute = "DFIR.Online.Route", PrefNetwork = "DFIR.Online.Network",
                 PrefPrediction = "DFIR.Online.Prediction", PrefOpponent = "DFIR.Online.Opponent";

    static readonly DFIR.Core.Prediction.PredictorType[] Predictions =
    {
        DFIR.Core.Prediction.PredictorType.Standard, DFIR.Core.Prediction.PredictorType.Player,
        DFIR.Core.Prediction.PredictorType.PlayerCharacter,
    };

    static readonly string[] Modes = { "DIRECT IP", "SERVER" };
    const int ModeDirect = 0, ModeServer = 1;

    sealed class Row
    {
        public string Label;
        public Func<string> Value;
        public Action<int> Change;
        public Action Activate;
        public Func<bool> Visible;
        public bool GapBefore;
        public Func<string> EditGet;

        public Action<string> EditSet;
        public Func<char, bool> EditAllowed;
        public int EditMaxLength;
        public TextMeshProUGUI LabelText, ValueText;
        public bool Selectable => Change != null || Activate != null;
        public bool IsVisible => Visible == null || Visible();
    }

    readonly List<Row> rows = new List<Row>();
    readonly MenuNav nav = new MenuNav();
    int selected;
    bool busy;

    int character, frameDelay, port, mode, network;
    RelayRoute route;
    string address, server, roomCode = "";
    int prediction;

    string opponent = "";
    List<string> knownOpponents = new List<string>();

    // Text editing
    Row editing;
    Keyboard editKeyboard;
    bool editArmed;
    float backspaceRepeatAt;
    string editBuffer = "";
    bool skipConfirmThisFrame;

    INetplayConnector connector;
    bool hosting;
    TextMeshProUGUI status, message, info;
    string localAddresses;

    void Awake()
    {
        Time.timeScale = 1f;
        character = Mathf.Clamp(PlayerPrefs.GetInt(PrefCharacter, Characters.Zen), 0, Characters.Count - 1);
        frameDelay = Mathf.Clamp(PlayerPrefs.GetInt(PrefDelay, 2), 0, MaxFrameDelay);
        port = Mathf.Clamp(PlayerPrefs.GetInt(PrefPort, DefaultPort), 1024, 65535);
        address = PlayerPrefs.GetString(PrefAddress, "");
        mode = Mathf.Clamp(PlayerPrefs.GetInt(PrefMode, ModeDirect), 0, Modes.Length - 1);
        server = PlayerPrefs.GetString(PrefServer, "");
        route = PlayerPrefs.GetInt(PrefRoute, 0) == 1 ? RelayRoute.Direct : RelayRoute.Relay;
        network = Mathf.Clamp(PlayerPrefs.GetInt(PrefNetwork, 0), 0, NetworkProfile.Presets.Length);
        prediction = Mathf.Clamp(PlayerPrefs.GetInt(PrefPrediction, 0), 0, Predictions.Length - 1);
        opponent = DFIR.Core.Prediction.ProfileStore.CleanName(PlayerPrefs.GetString(PrefOpponent, ""));
        knownOpponents = new DFIR.Core.Prediction.ProfileStore(System.IO.Path.Combine(Application.persistentDataPath, "Profiles")).KnownPlayers();
        localAddresses = LocalAddresses();
        SetupCamera();
        UiKit.EnsureEventSystem();
        BuildUI();
        selected = FirstSelectable();
        Refresh();
    }

    static void SetupCamera()
    {
        Camera cam = Camera.main;
        if (cam == null)
        {
            var go = new GameObject("Main Camera");
            go.tag = "MainCamera";
            cam = go.AddComponent<Camera>();
        }
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = Color.black;
        cam.cullingMask = 0;
    }

    Row TextRow(string label, Func<string> get, Action<string> set, Func<char, bool> allowed, int maxLength, string empty, Func<bool> visible)
    {
        var row = new Row
        {
            Label = label,
            Value = () => get().Length > 0 ? get() : empty,
            EditGet = get,
            EditSet = set,
            EditAllowed = allowed,
            EditMaxLength = maxLength,
            Visible = visible,
        };
        row.Activate = () => BeginEdit(row);
        return row;
    }

    static bool AddressChar(char ch) => char.IsLetterOrDigit(ch) || ch == '.' || ch == ':' || ch == '-';

    void BuildUI()
    {
        var canvas = UiKit.CreateCanvas("OnlineCanvas", transform);
        Transform c = UiKit.CreateContainer("Main", canvas.transform);

        UiKit.CreateText("Title", c, "ONLINE", 90, new Vector2(0.5f, 1f), new Vector2(0, -95f), new Vector2(1800, 130));

        Func<bool> direct = () => mode == ModeDirect;
        Func<bool> viaServer = () => mode == ModeServer;

        rows.Add(new Row
        {
            Label = "CHARACTER",
            Value = () => Characters.Get(character).Name,
            Change = d => character = Wrap(character + d, Characters.Count),
        });
        rows.Add(new Row
        {
            Label = "FRAME DELAY",
            Value = () => frameDelay + (frameDelay == 1 ? " FRAME" : " FRAMES"),
            Change = d => frameDelay = Mathf.Clamp(frameDelay + d, 0, MaxFrameDelay),
        });
        rows.Add(new Row
        {
            Label = "PREDICTION",
            Value = () => DFIR.Core.Prediction.InputPredictors.Name(Predictions[prediction]) +
                          (prediction == 0 ? "  (PLAIN GGPO)" : "  (OPPONENT'S INPUT PROFILE)"),
            Change = d => prediction = Wrap(prediction + d, Predictions.Length),
        });
        var opponentRow = TextRow("OPPONENT", () => opponent, text => opponent = DFIR.Core.Prediction.ProfileStore.CleanName(text),
            ch => char.IsLetterOrDigit(ch) || ch == ' ' || ch == '-' || ch == '_', 24, "(UNKNOWN - ENTER TO TYPE A NAME)", null);
        opponentRow.Change = d =>
        {
            var list = new List<string> { "" };
            list.AddRange(knownOpponents);
            int i = Math.Max(0, list.IndexOf(opponent));
            opponent = list[Wrap(i + d, list.Count)];
        };
        rows.Add(opponentRow);
        rows.Add(new Row
        {
            Label = "CONNECTION",
            Value = () => Modes[mode],
            Change = d => { mode = Wrap(mode + d, Modes.Length); info.text = InfoText(); },
            GapBefore = true,
        });

        var portRow = TextRow("PORT", () => port.ToString(CultureInfo.InvariantCulture),
             text => { if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) && p >= 1024 && p <= 65535) port = p; },
             ch => ch >= '0' && ch <= '9', 5, "", direct);
        portRow.Change = d => port = Mathf.Clamp(port + d, 1024, 65535);
        rows.Add(portRow);
        rows.Add(new Row { Label = "HOST GAME", Activate = StartHosting, Visible = direct, GapBefore = true });
        var addressRow = TextRow("HOST ADDRESS", () => address, text => address = text.Trim(), AddressChar, 64, "(PRESS ENTER TO TYPE)", direct);
        addressRow.GapBefore = true;
        rows.Add(addressRow);
        rows.Add(new Row { Label = "JOIN GAME", Activate = StartJoining, Visible = direct });

        rows.Add(TextRow("SERVER ADDRESS", () => server, text => server = text.Trim(), AddressChar, 64, "(PRESS ENTER TO TYPE)", viaServer));
        rows.Add(new Row
        {
            Label = "ROUTE",
            Value = () => route == RelayRoute.Relay ? "RELAY (THROUGH THE SERVER)" : "DIRECT (PEER TO PEER)",
            Change = d => route = route == RelayRoute.Relay ? RelayRoute.Direct : RelayRoute.Relay,
            Visible = viaServer,
        });
        rows.Add(new Row
        {
            Label = "NETWORK",
            Value = NetworkText,
            Change = d => network = Wrap(network + d, NetworkProfile.Presets.Length + 1),
            Visible = () => mode == ModeServer && route == RelayRoute.Relay,
        });
        rows.Add(new Row { Label = "CREATE ROOM", Activate = CreateRoom, Visible = viaServer, GapBefore = true });
        var codeRow = TextRow("ROOM CODE", () => roomCode, text => roomCode = RelayProtocol.NormalizeCode(text),
            ch => char.IsLetterOrDigit(ch), RelayProtocol.CodeLength, "(PRESS ENTER TO TYPE)", viaServer);
        codeRow.GapBefore = true;
        rows.Add(codeRow);
        rows.Add(new Row { Label = "JOIN ROOM", Activate = JoinRoom, Visible = viaServer });

        rows.Add(new Row { Label = "BACK", Activate = () => LoadScene(mainMenuScene), GapBefore = true });

        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            bool button = row.Value == null;
            var align = button ? TextAlignmentOptions.Center : TextAlignmentOptions.Left;
            row.LabelText = UiKit.CreateText("Label" + i, c, row.Label, 40, new Vector2(0.5f, 0.5f),
                                             new Vector2(button ? ButtonX : LabelX, 0), new Vector2(button ? 500f : 460f, RowSpacing), align);
            if (row.Value != null)
                row.ValueText = UiKit.CreateText("Value" + i, c, "", 32, new Vector2(0.5f, 0.5f),
                                                 new Vector2(ValueX, 0), new Vector2(760f, RowSpacing));
            if (row.ValueText != null) AutoShrink(row.ValueText, 20f);
            int index = i;
            foreach (var t in new[] { row.LabelText, row.ValueText })
            {
                if (t == null) continue;
                t.raycastTarget = true;
                var item = t.gameObject.AddComponent<MenuTextItem>();
                item.onHover = () => { if (CanNavigate() && rows[index].IsVisible) Select(index); };
                item.onClick = () => { if (CanNavigate() && rows[index].IsVisible) { Select(index); Confirm(); } };
            }
        }

        info = UiKit.CreateText("Info", c, InfoText(), 26, new Vector2(0.5f, 0f), new Vector2(0, 215f), new Vector2(1800, 90));
        info.color = UiKit.Dim;
        status = UiKit.CreateText("Status", c, "", 34, new Vector2(0.5f, 0f), new Vector2(0, 155f), new Vector2(1800, 50));
        status.color = UiKit.Gold;
        message = UiKit.CreateText("Message", c, "", 30, new Vector2(0.5f, 0f), new Vector2(0, 110f), new Vector2(1800, 50));
        message.color = new Color(1f, 0.4f, 0.35f);
        var hint = UiKit.CreateText("Hint", c,
            "UP / DOWN SELECT    LEFT / RIGHT CHANGE    ENTER CONFIRM / TYPE    ESC BACK      IN THE MATCH: WASD + J K U I, OR ANY GAMEPAD", 26,
            new Vector2(0.5f, 0f), new Vector2(0, 55f), new Vector2(1850, 50));
        hint.color = UiKit.Dim;
        AutoShrink(hint, 16f);
    }

    static void AutoShrink(TextMeshProUGUI t, float min)
    {
        t.fontSizeMax = t.fontSize;
        t.fontSizeMin = min;
        t.enableAutoSizing = true;
    }

    string NetworkText()
    {
        if (network == 0) return "SERVER DEFAULT";
        var p = NetworkProfile.Presets[network - 1];
        return p.Name + (p.Profile.IsNone ? "" : "  (" + p.Profile.Describe() + ")");
    }

    string InfoText()
    {
        if (mode == ModeServer)
            return "SERVER ADDRESS = THE ADDRESS SHOWN IN THE SERVER PC'S WINDOW (Tools/RelayServer).\n" +
                   "NOBODY FORWARDS PORTS. THE ROOM CREATOR IS PLAYER 1 AND PICKS ROUTE, NETWORK AND FRAME DELAY.";
        return "THIS PC ON YOUR NETWORK: " + localAddresses + "\n" +
               "OVER THE INTERNET THE HOST FORWARDS THE UDP PORT ON ITS ROUTER AND SHARES ITS PUBLIC IP ADDRESS";
    }

    static string LocalAddresses()
    {
        var ips = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !ips.Contains(ua.Address.ToString()))
                        ips.Add(ua.Address.ToString());
            }
        }
        catch (Exception e) { Debug.LogWarning("[Online] Could not list network addresses: " + e.Message); }
        return ips.Count > 0 ? string.Join("   ", ips.GetRange(0, Mathf.Min(3, ips.Count))) : "UNKNOWN";
    }

    static int Wrap(int v, int count) => ((v % count) + count) % count;

    bool CanNavigate() => !busy && connector == null && editing == null;

    void Update()
    {
        if (busy) return;
        if (connector != null) { UpdateConnector(); return; }
        if (editing != null) { UpdateEditing(); return; }
        if (skipConfirmThisFrame) { skipConfirmThisFrame = false; return; }

        if (MenuNav.BackPressed()) { LoadScene(mainMenuScene); return; }

        int step = nav.ReadStep();
        if (step != 0) Select(NextSelectable(selected, step));

        int change = nav.ReadHorizontalStep();
        if (change != 0 && rows[selected].Change != null)
        {
            rows[selected].Change(change);
            SavePrefs();
            Refresh();
        }
        if (MenuNav.ConfirmPressed()) Confirm();

        for (int i = 0; i < rows.Count; i++)
        {
            float target = i == selected ? 1.08f : 1f;
            Transform tr = rows[i].LabelText.transform;
            tr.localScale = Vector3.Lerp(tr.localScale, Vector3.one * target, Time.unscaledDeltaTime * 15f);
        }
    }

    void Confirm()
    {
        var row = rows[selected];
        if (row.Activate != null) row.Activate();
        else if (row.Change != null) { row.Change(1); SavePrefs(); Refresh(); }
    }

    void Select(int index)
    {
        if (index < 0) return;
        selected = index;
        Refresh();
    }

    int FirstSelectable()
    {
        for (int i = 0; i < rows.Count; i++) if (rows[i].Selectable && rows[i].IsVisible) return i;
        return 0;
    }

    int NextSelectable(int from, int dir)
    {
        int i = from;
        for (int n = 0; n < rows.Count; n++)
        {
            i = Wrap(i + dir, rows.Count);
            if (rows[i].Selectable && rows[i].IsVisible) return i;
        }
        return from;
    }

    void Refresh()
    {
        float units = 0;
        foreach (var row in rows)
            if (row.IsVisible) units += row.GapBefore ? 1.45f : 1f;
        float spacing = Mathf.Min(RowSpacing, (TopY - LowestRowBottom) / Mathf.Max(1f, units - 0.5f));
        float y = TopY;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            bool visible = row.IsVisible;
            row.LabelText.gameObject.SetActive(visible);
            if (row.ValueText != null) row.ValueText.gameObject.SetActive(visible);
            if (!visible) continue;
            if (row.GapBefore) y -= spacing * 0.45f;
            SetY(row.LabelText, y);
            if (row.ValueText != null) SetY(row.ValueText, y);
            y -= spacing;

            bool sel = i == selected;
            Color col = sel ? UiKit.Highlight : UiKit.Dim;
            row.LabelText.color = col;
            if (row.ValueText == null) continue;
            if (row == editing)
            {
                bool caret = (int)(Time.unscaledTime * 2f) % 2 == 0;
                row.ValueText.text = editBuffer + (caret ? "_" : " ");
                row.ValueText.color = UiKit.Gold;
            }
            else
            {
                string v = row.Value();
                row.ValueText.text = row.Change != null ? "<  " + v + "  >" : v;
                row.ValueText.color = sel ? Color.white : col;
            }
        }
    }

    static void SetY(TextMeshProUGUI t, float y)
    {
        var rt = t.rectTransform;
        rt.anchoredPosition = new Vector2(rt.anchoredPosition.x, y);
    }

    void SavePrefs()
    {
        PlayerPrefs.SetInt(PrefCharacter, character);
        PlayerPrefs.SetInt(PrefDelay, frameDelay);
        PlayerPrefs.SetInt(PrefPort, port);
        PlayerPrefs.SetString(PrefAddress, address);
        PlayerPrefs.SetInt(PrefMode, mode);
        PlayerPrefs.SetString(PrefServer, server);
        PlayerPrefs.SetInt(PrefRoute, route == RelayRoute.Direct ? 1 : 0);
        PlayerPrefs.SetInt(PrefNetwork, network);
        PlayerPrefs.SetInt(PrefPrediction, prediction);
        PlayerPrefs.SetString(PrefOpponent, opponent);
        PlayerPrefs.Save();
    }

    void BeginEdit(Row row)
    {
        editing = row;
        editBuffer = row.EditGet();
        message.text = "";
        editArmed = false;
        editKeyboard = Keyboard.current;
        if (editKeyboard != null) editKeyboard.onTextInput += OnTextInput;
        Refresh();
    }

    void EndEdit(bool keep)
    {
        if (keep) editing.EditSet(editBuffer);
        DetachKeyboard();
        editing = null;
        skipConfirmThisFrame = true;
        nav.Reset();
        SavePrefs();
        Refresh();
    }

    void DetachKeyboard()
    {
        if (editKeyboard != null) editKeyboard.onTextInput -= OnTextInput;
        editKeyboard = null;
    }

    void OnTextInput(char ch)
    {
        if (editArmed) AddText(ch.ToString());
    }

    void AddText(string text)
    {
        if (editing == null) return;
        foreach (char ch in text)
        {
            if (editBuffer.Length >= editing.EditMaxLength) break;
            if (editing.EditAllowed(ch)) editBuffer += ch;
        }
    }

    void UpdateEditing()
    {
        var kb = Keyboard.current;
        if (kb != editKeyboard && editing != null)
        {
            DetachKeyboard();
            editKeyboard = kb;
            if (kb != null) kb.onTextInput += OnTextInput;
        }
        if (kb != null)
        {
            if (!editArmed && !kb.jKey.isPressed && !kb.spaceKey.isPressed && !kb.enterKey.isPressed && !kb.numpadEnterKey.isPressed)
                editArmed = true;
            if (editArmed && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)) { EndEdit(true); return; }
            if (kb.escapeKey.wasPressedThisFrame) { EndEdit(false); return; }
            if (kb.backspaceKey.wasPressedThisFrame || (kb.backspaceKey.isPressed && Time.unscaledTime >= backspaceRepeatAt))
            {
                if (editBuffer.Length > 0) editBuffer = editBuffer.Substring(0, editBuffer.Length - 1);
                backspaceRepeatAt = Time.unscaledTime + (kb.backspaceKey.wasPressedThisFrame ? 0.4f : 0.05f);
            }
            if (kb.ctrlKey.isPressed && kb.vKey.wasPressedThisFrame) AddText(GUIUtility.systemCopyBuffer ?? "");
        }
        var pads = Gamepad.all;
        for (int i = 0; i < pads.Count; i++)
            if (pads[i].buttonEast.wasPressedThisFrame || pads[i].buttonSouth.wasPressedThisFrame) { EndEdit(pads[i].buttonSouth.wasPressedThisFrame); return; }
        Refresh();
    }

    bool SplitAddress(string text, int defaultPort, string example, out string host, out int hostPort)
    {
        host = (text ?? "").Trim();
        hostPort = defaultPort;
        int colon = host.LastIndexOf(':');
        if (colon >= 0)
        {
            if (!int.TryParse(host.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out hostPort) ||
                hostPort < 1 || hostPort > 65535)
            {
                message.text = "THE ADDRESS MUST LOOK LIKE " + example;
                return false;
            }
            host = host.Substring(0, colon);
        }
        return true;
    }
    void Begin(INetplayConnector c, bool isHost, string statusText)
    {
        connector = c;
        hosting = isHost;
        status.text = statusText;
        CheckFailed();
    }

    void StartHosting()
    {
        message.text = "";
        int seed = Environment.TickCount & 0x7fffffff;
        Begin(NetplayHandshake.Host(port, FightGame.NetVersion, character, seed, frameDelay), true,
              "WAITING FOR AN OPPONENT ON PORT " + port + "...    ESC TO CANCEL");
    }

    void StartJoining()
    {
        message.text = "";
        if (!SplitAddress(address, port, "192.168.1.20 OR 192.168.1.20:7000", out string host, out int remotePort)) return;
        if (host.Length == 0)
        {
            message.text = "TYPE THE HOST'S ADDRESS FIRST (HOST ADDRESS, THEN ENTER)";
            Select(rows.FindIndex(r => r.Label == "HOST ADDRESS"));
            return;
        }
        Begin(NetplayHandshake.Join(host, remotePort, FightGame.NetVersion, character), false,
              "CONNECTING TO " + host.ToUpperInvariant() + ":" + remotePort + "...    ESC TO CANCEL");
    }

    bool ServerEndpoint(out string host, out int serverPort)
    {
        message.text = "";
        if (!SplitAddress(server, RelayProtocol.DefaultServerPort, "192.168.1.30 OR 192.168.1.30:7100", out host, out serverPort)) return false;
        if (host.Length > 0) return true;
        message.text = "TYPE THE SERVER'S ADDRESS FIRST (SERVER ADDRESS, THEN ENTER)";
        Select(rows.FindIndex(r => r.Label == "SERVER ADDRESS"));
        return false;
    }

    void CreateRoom()
    {
        if (!ServerEndpoint(out string host, out int serverPort)) return;
        string profile = network == 0 ? "default" : NetworkProfile.Presets[network - 1].Profile.ToSpec();
        Begin(RoomClient.CreateRoom(host, serverPort, FightGame.NetVersion, character, frameDelay, route, profile), true,
              "ASKING THE SERVER FOR A ROOM...    ESC TO CANCEL");
    }

    void JoinRoom()
    {
        if (!ServerEndpoint(out string host, out int serverPort)) return;
        if (roomCode.Length == 0)
        {
            message.text = "TYPE THE ROOM CODE FIRST (ROOM CODE, THEN ENTER)";
            Select(rows.FindIndex(r => r.Label == "ROOM CODE"));
            return;
        }
        Begin(RoomClient.JoinRoom(host, serverPort, roomCode, FightGame.NetVersion, character), false,
              "JOINING ROOM " + roomCode + "...    ESC TO CANCEL");
    }

    void UpdateConnector()
    {
        if (MenuNav.BackPressed())
        {
            CancelConnector();
            status.text = "";
            return;
        }
        connector.Poll();
        if (CheckFailed()) return;
        if (connector is RoomClient room && hosting && room.State == ConnectState.Waiting && room.RoomCode.Length > 0)
            status.text = "ROOM CODE:  " + room.RoomCode + "    GIVE IT TO YOUR OPPONENT - WAITING...    ESC TO CANCEL";
        if (connector.State != ConnectState.Ready) return;

        var c = connector;
        c.Dispose();
        connector = null;
        status.text = "OPPONENT FOUND - " + Characters.Get(c.P1Character).Name + " VS " + Characters.Get(c.P2Character).Name;
        FightLaunch.StartNetplay(c.LocalPlayer, c.LocalPort, c.RemoteHost, c.RemotePort, c.FrameDelay,
                                 new MatchSettings(c.Seed, c.P1Character, c.P2Character), fromLobby: true, description: c.Description,
                                 prediction: Predictions[prediction], opponent: opponent);
        LoadScene(fightSceneName);
    }

    bool CheckFailed()
    {
        if (connector == null || connector.State != ConnectState.Failed) return false;
        message.text = (hosting ? "COULD NOT HOST: " : "COULD NOT JOIN: ") + connector.Error;
        status.text = "";
        CancelConnector();
        return true;
    }

    void CancelConnector()
    {
        connector?.Dispose();
        connector = null;
        skipConfirmThisFrame = true;
        nav.Reset();
    }

    void OnDestroy()
    {
        connector?.Dispose();
        DetachKeyboard();
    }

    void LoadScene(string sceneName)
    {
        if (!Application.CanStreamedLevelBeLoaded(sceneName))
        {
            Debug.LogError($"[Online] Scene '{sceneName}' is not in the build settings.");
            message.text = $"SCENE '{sceneName.ToUpperInvariant()}' IS NOT IN THE BUILD SETTINGS";
            return;
        }
        busy = true;
        SceneManager.LoadScene(sceneName);
    }
}
