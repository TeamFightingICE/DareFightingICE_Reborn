// CharacterSelect.cs

using System;
using System.Collections.Generic;
using DFIR.Core.AI;
using DFIR.Core.Sim;
using DFIR.Game;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.InputSystem;

public class CharacterSelect : MonoBehaviour
{
    public string fightSceneName = "Fight";
    public string mainMenuScene = "MainMenu";

    const float RowSpacing = 56f;
    const float HeaderX = -440f, LabelX = -400f, ValueX = 120f, ButtonX = 0f;

    sealed class Row
    {
        public string Label;
        public Func<string> Value;

        public Action<int> Change;
        public Action Activate;
        public Func<bool> Enabled;
        public TextMeshProUGUI LabelText, ValueText;
        public bool Selectable => Change != null || Activate != null;
        public bool CanSelect => Selectable && (Enabled == null || Enabled());
    }
    readonly List<Row> rows = new List<Row>();
    readonly MenuNav nav = new MenuNav();
    string[] controlOptions;
    int selected;
    bool busy;
    TextMeshProUGUI message;
    RectTransform mainRoot;
    MoveListPanel moveList;
    int padCount = -1;

    void Awake()
    {
        Time.timeScale = 1f;
        controlOptions = BuildControlOptions();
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

    static string[] BuildControlOptions()
    {
        var list = new List<string> { "HUMAN" };
        list.AddRange(AiRegistry.Names);
        return list.ToArray();
    }

    void AddPlayerRows(int p)
    {
        var setup = FightLaunch.Players[p];
        rows.Add(new Row { Label = "PLAYER " + (p + 1) });
        rows.Add(new Row
        {
            Label = "CHARACTER",
            Value = () => Characters.Get(Characters.IsValid(setup.Character) ? setup.Character : 0).Name,
            Change = d => setup.Character = Wrap(setup.Character + d, Characters.Count),
        });
        rows.Add(new Row
        {
            Label = "CONTROL",
            Value = () => setup.IsHuman ? "HUMAN" : setup.Ai.ToUpperInvariant(),
            Change = d =>
            {
                int i = Array.IndexOf(controlOptions, setup.IsHuman ? "HUMAN" : setup.Ai.ToUpperInvariant());
                i = Wrap((i < 0 ? 0 : i) + d, controlOptions.Length);
                setup.Ai = i == 0 ? null : controlOptions[i];
            },
        });
        rows.Add(new Row
        {
            Label = "DEVICE",
            Value = () => setup.IsHuman ? DeviceText(setup.Device) : "-",
            Change = d => { if (setup.IsHuman) setup.Device = (ControlDevice)Wrap((int)setup.Device + d, 4); },
            Enabled = () => setup.IsHuman,
        });
    }

    static string DeviceText(ControlDevice d)
    {
        string label = PlayerSetup.DeviceLabel(d);
        int needed = d == ControlDevice.Gamepad1 ? 1 : d == ControlDevice.Gamepad2 ? 2 : 0;
        if (Gamepad.all.Count < needed) label += " (MISSING)";
        return label;
    }

    static int Wrap(int v, int count) => ((v % count) + count) % count;


    void AddVersusRows()
    {
        AddPlayerRows(0);
        AddPlayerRows(1);
        rows.Add(new Row
        {
            Label = "REPEAT COUNT",
            Value = () => FightLaunch.MatchCount + (FightLaunch.MatchCount == 1 ? " MATCH" : " MATCHES"),
            Change = d =>
            {
                int i = Array.IndexOf(FightLaunch.RepeatCounts, FightLaunch.MatchCount);
                FightLaunch.MatchCount = FightLaunch.RepeatCounts[Wrap((i < 0 ? 0 : i) + d, FightLaunch.RepeatCounts.Length)];
            },
        });
        rows.Add(new Row { Label = "START GAME", Activate = StartFight });
        rows.Add(new Row { Label = "MOVE LIST", Activate = OpenMoveList });
        rows.Add(new Row { Label = "BACK", Activate = () => LoadScene(mainMenuScene) });
    }

    void AddTrainingRows()
    {
        var setup = FightLaunch.TrainingPlayer;
        rows.Add(new Row { Label = "YOU" });
        rows.Add(new Row
        {
            Label = "CHARACTER",
            Value = () => Characters.Get(Characters.IsValid(setup.Character) ? setup.Character : 0).Name,
            Change = d => setup.Character = Wrap(setup.Character + d, Characters.Count),
        });
        rows.Add(new Row
        {
            Label = "DEVICE",
            Value = () => DeviceText(setup.Device),
            Change = d => setup.Device = (ControlDevice)Wrap((int)setup.Device + d, 4),
        });
        rows.Add(new Row { Label = "DUMMY: " + Characters.Get(FightLaunch.TrainingDummy).Name });
        rows.Add(new Row { Label = "START TRAINING", Activate = StartTraining });
        rows.Add(new Row { Label = "MOVE LIST", Activate = OpenMoveList });
        rows.Add(new Row { Label = "BACK", Activate = () => LoadScene(mainMenuScene) });
    }

    void BuildUI()
    {
        var canvas = UiKit.CreateCanvas("CharacterSelectCanvas", transform);
        mainRoot = UiKit.CreateContainer("Main", canvas.transform);
        Transform c = mainRoot;

        bool training = FightLaunch.SelectForTraining;
        UiKit.CreateText("Title", c, training ? "TRAINING" : "CHARACTER SELECT", 90, new Vector2(0.5f, 1f), new Vector2(0, -95f), new Vector2(1800, 130));

        if (training) AddTrainingRows();
        else AddVersusRows();

        float y = training ? 240f : 340f;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            bool header = !row.Selectable;
            bool button = row.Activate != null;
            if (header && i > 0) y -= RowSpacing * 0.4f;
            if (row.Label == "REPEAT COUNT" || (button && (row.Label == "START GAME" || row.Label == "START TRAINING"))) y -= RowSpacing * 0.4f;

            float labelX = button ? ButtonX : header ? HeaderX : LabelX;
            var align = button ? TextAlignmentOptions.Center : TextAlignmentOptions.Left;
            row.LabelText = UiKit.CreateText("Label" + i, c, row.Label, header ? 46 : 40, new Vector2(0.5f, 0.5f),
                                             new Vector2(labelX, y), new Vector2(button ? 500f : 460f, RowSpacing), align);
            if (header) row.LabelText.color = Color.white;

            if (row.Value != null)
                row.ValueText = UiKit.CreateText("Value" + i, c, "", 34, new Vector2(0.5f, 0.5f),
                                                 new Vector2(ValueX, y), new Vector2(600f, RowSpacing));

            if (row.Selectable)
            {
                int index = i;
                foreach (var t in new[] { row.LabelText, row.ValueText })
                {
                    if (t == null) continue;
                    t.raycastTarget = true;
                    var item = t.gameObject.AddComponent<MenuTextItem>();
                    item.onHover = () => { if (!busy && rows[index].CanSelect) Select(index); };
                    item.onClick = () => { if (!busy && rows[index].CanSelect) { Select(index); Confirm(); } };
                }
            }
            y -= RowSpacing;
        }

        message = UiKit.CreateText("Message", c, "", 30, new Vector2(0.5f, 0f), new Vector2(0, 120f), new Vector2(1800, 50));
        message.color = new Color(1f, 0.4f, 0.35f);
        var hint = UiKit.CreateText("Hint", c, "UP / DOWN SELECT    LEFT / RIGHT CHANGE    ENTER CONFIRM    ESC BACK", 28,
                                    new Vector2(0.5f, 0f), new Vector2(0, 60f), new Vector2(1800, 50));
        hint.color = UiKit.Dim;

        moveList = new MoveListPanel(canvas.transform, transform);
    }

    void OpenMoveList()
    {
        mainRoot.gameObject.SetActive(false);
        moveList.Open(FightLaunch.SelectForTraining ? FightLaunch.TrainingPlayer.Character : FightLaunch.Players[0].Character, () =>
        {
            mainRoot.gameObject.SetActive(true);
            nav.Reset();
            Refresh();
        });
    }

    void OnDestroy() => moveList?.Destroy();

    void Update()
    {
        if (busy) return;
        if (moveList.IsOpen)
        {
            moveList.Tick();
            return;
        }
        if (MenuNav.BackPressed()) { LoadScene(mainMenuScene); return; }
        if (Gamepad.all.Count != padCount)
        {
            string keep = message.text;
            Refresh();
            message.text = keep;
        }

        int step = nav.ReadStep();
        if (step != 0) Select(NextSelectable(selected, step));

        int change = nav.ReadHorizontalStep();
        if (change != 0 && rows[selected].Change != null)
        {
            rows[selected].Change(change);
            Refresh();
        }
        if (MenuNav.ConfirmPressed()) Confirm();

        for (int i = 0; i < rows.Count; i++)
        {
            if (!rows[i].Selectable) continue;
            float target = i == selected ? 1.08f : 1f;
            Transform tr = rows[i].LabelText.transform;
            tr.localScale = Vector3.Lerp(tr.localScale, Vector3.one * target, Time.unscaledDeltaTime * 15f);
        }
    }
    void Confirm()
    {
        var row = rows[selected];
        if (row.Activate != null) row.Activate();
        else if (row.Change != null) { row.Change(1); Refresh(); }
    }

    void Select(int index)
    {
        selected = index;
        Refresh();
    }

    int FirstSelectable()
    {
        for (int i = 0; i < rows.Count; i++) if (rows[i].CanSelect) return i;
        return 0;
    }

    int NextSelectable(int from, int dir)
    {
        int i = from;
        for (int n = 0; n < rows.Count; n++)
        {
            i = Wrap(i + dir, rows.Count);
            if (rows[i].CanSelect) return i;
        }
        return from;
    }

    void Refresh()
    {
        padCount = Gamepad.all.Count;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (!row.Selectable) continue;
            bool sel = i == selected;
            bool enabled = row.Enabled == null || row.Enabled();
            Color col = sel ? UiKit.Highlight : UiKit.Dim;
            if (!enabled) col = new Color(0.3f, 0.3f, 0.33f);
            row.LabelText.color = col;
            if (row.ValueText != null)
            {
                string v = row.Value();
                row.ValueText.text = enabled && row.Change != null ? "<  " + v + "  >" : v;
                row.ValueText.color = sel && enabled ? Color.white : col;
            }
        }
        if (message != null) message.text = "";
    }

    void StartTraining()
    {
        FightLaunch.StartTraining();
        LoadScene(fightSceneName);
    }

    void StartFight()
    {
        var a = FightLaunch.Players[0];
        var b = FightLaunch.Players[1];
        if (a.IsHuman && b.IsHuman && a.Device == b.Device)
        {
            message.text = "BOTH PLAYERS USE " + PlayerSetup.DeviceLabel(a.Device) + " - PICK DIFFERENT DEVICES";
            return;
        }
        FightLaunch.StartLocalVersus();
        LoadScene(fightSceneName);
    }

    void LoadScene(string sceneName)
    {
        if (!Application.CanStreamedLevelBeLoaded(sceneName))
        {
            Debug.LogError($"[CharacterSelect] Scene '{sceneName}' is not in the build settings.");
            message.text = $"SCENE '{sceneName.ToUpperInvariant()}' IS NOT IN THE BUILD SETTINGS";
            return;
        }
        busy = true;
        SceneManager.LoadScene(sceneName);
    }
}
