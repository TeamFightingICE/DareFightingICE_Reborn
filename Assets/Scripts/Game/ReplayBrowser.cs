// Replay Browser

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using DFIR.Core.Replay;
using DFIR.Core.Sim;
using DFIR.Game;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.InputSystem;

public class ReplayBrowser : MonoBehaviour
{
    public string fightSceneName = "Fight";
    public string mainMenuScene = "MainMenu";

    const int VisibleRows = 8;
    const float RowSpacing = 78f;

    readonly List<ReplayFileInfo> replays = new List<ReplayFileInfo>();
    readonly List<TextMeshProUGUI> rows = new List<TextMeshProUGUI>();
    readonly MenuNav nav = new MenuNav();
    TextMeshProUGUI emptyText, detail, hint, confirm;
    int selected, scroll;
    bool confirmingDelete, busy;

    void Awake()
    {
        Time.timeScale = 1f;
        UiKit.EnsureEventSystem();
        BuildUI();
        Refresh();
    }

    void BuildUI()
    {
        var canvas = UiKit.CreateCanvas("ReplayBrowserCanvas", transform);
        Transform c = canvas.transform;
        UiKit.CreateFullscreenImage("Background", c, Color.black);

        var title = UiKit.CreateText("Title", c, "REPLAYS", 96, new Vector2(0.5f, 1f), new Vector2(0, -110f), new Vector2(1800, 140));
        title.color = Color.white;

        for (int i = 0; i < VisibleRows; i++)
        {
            var t = UiKit.CreateText("Row" + i, c, "", 40, new Vector2(0.5f, 1f), new Vector2(0, -250f - i * RowSpacing), new Vector2(1700, RowSpacing * 0.9f));
            t.raycastTarget = true;
            t.enableAutoSizing = true;
            t.fontSizeMin = 22f;
            t.fontSizeMax = 40f;
            int row = i;
            var item = t.gameObject.AddComponent<MenuTextItem>();
            item.onHover = () => { if (!busy && !confirmingDelete && scroll + row < replays.Count) Select(scroll + row); };
            item.onClick = () => { if (!busy && !confirmingDelete && scroll + row < replays.Count) { Select(scroll + row); Watch(); } };
            rows.Add(t);
        }

        emptyText = UiKit.CreateText("Empty", c, "NO REPLAYS SAVED YET\n\nFINISHED MATCHES ARE SAVED AUTOMATICALLY", 44,
                                     new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1600, 300));
        emptyText.color = UiKit.Dim;
        emptyText.textWrappingMode = TextWrappingModes.Normal;

        detail = UiKit.CreateText("Detail", c, "", 30, new Vector2(0.5f, 0f), new Vector2(0, 170f), new Vector2(1800, 50));
        detail.color = UiKit.Dim;

        hint = UiKit.CreateText("Hint", c, "UP / DOWN SELECT    ENTER WATCH    DELETE REMOVE    ESC BACK", 28,
                                new Vector2(0.5f, 0f), new Vector2(0, 80f), new Vector2(1800, 50));
        hint.color = UiKit.Dim;

        confirm = UiKit.CreateText("Confirm", c, "", 40, new Vector2(0.5f, 0f), new Vector2(0, 120f), new Vector2(1800, 60));
        confirm.color = new Color(1f, 0.4f, 0.35f);
    }

    void Refresh()
    {
        replays.Clear();
        try { replays.AddRange(ReplayFile.ListReplays(FightBootstrap.ReplayDirectory)); }
        catch (Exception e) { Debug.LogWarning("[Replays] Could not list replays: " + e.Message); }
        selected = Mathf.Clamp(selected, 0, Mathf.Max(0, replays.Count - 1));
        scroll = Mathf.Clamp(scroll, 0, Mathf.Max(0, replays.Count - VisibleRows));
        emptyText.gameObject.SetActive(replays.Count == 0);
        RedrawRows();
    }

    void Update()
    {
        if (busy) return;

        if (confirmingDelete)
        {
            if (MenuNav.ConfirmPressed()) DeleteSelected();
            else if (MenuNav.BackPressed()) SetConfirm(false);
            return;
        }

        if (MenuNav.BackPressed()) { LoadScene(mainMenuScene); return; }
        if (replays.Count == 0) return;

        int step = nav.ReadStep();
        if (step != 0) Select((selected + step + replays.Count) % replays.Count);
        if (MenuNav.ConfirmPressed()) Watch();
        else if (DeletePressed()) SetConfirm(true);

        for (int i = 0; i < rows.Count; i++)
        {
            float target = scroll + i == selected ? 1.06f : 1f;
            Transform tr = rows[i].transform;
            tr.localScale = Vector3.Lerp(tr.localScale, Vector3.one * target, Time.unscaledDeltaTime * 15f);
        }
    }

    static bool DeletePressed()
    {
        var kb = Keyboard.current;
        if (kb != null && kb.deleteKey.wasPressedThisFrame) return true;
        var pads = Gamepad.all;
        for (int i = 0; i < pads.Count; i++)
            if (pads[i].buttonWest.wasPressedThisFrame) return true;
        return false;
    }

    void Select(int index)
    {
        selected = index;
        if (selected < scroll) scroll = selected;
        if (selected >= scroll + VisibleRows) scroll = selected - VisibleRows + 1;
        RedrawRows();
    }

    void RedrawRows()
    {
        for (int i = 0; i < rows.Count; i++)
        {
            int index = scroll + i;
            if (index >= replays.Count) { rows[i].text = ""; continue; }
            rows[i].text = RowText(replays[index].Header);
            rows[i].color = index == selected ? UiKit.Highlight : UiKit.Dim;
        }
        if (replays.Count > 0)
        {
            var h = replays[selected].Header;
            bool compatible = SimFingerprint.CanPlay(h);
            detail.text = Path.GetFileName(replays[selected].FilePath) + "    " + (selected + 1) + " / " + replays.Count +
                          (compatible ? "" : "    GAME VERSION " + h.GameVersion + " HAS DIFFERENT GAMEPLAY (CANNOT PLAY)");
            detail.color = compatible ? UiKit.Dim : new Color(1f, 0.4f, 0.35f);
        }
        else detail.text = "";
    }

    static string RowText(ReplayHeader h)
    {
        string date;
        try { date = new DateTime(h.CreatedUtcTicks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd  HH:mm", CultureInfo.InvariantCulture); }
        catch (ArgumentOutOfRangeException) { date = "????-??-??"; }
        int secs = h.FrameCount / SimConstants.FramesPerSecond;
        return $"{date}    {h.Summary}    {secs / 60}:{secs % 60:00}";
    }

    void SetConfirm(bool value)
    {
        confirmingDelete = value;
        confirm.text = value ? "DELETE THIS REPLAY?   ENTER = YES   ESC = NO" : "";
        hint.gameObject.SetActive(!value);
        nav.Reset();
    }

    void DeleteSelected()
    {
        string path = replays[selected].FilePath;
        try
        {
            File.Delete(path);
            string stats = Path.ChangeExtension(path, null) + ".netstats.csv";
            if (File.Exists(stats)) File.Delete(stats);
        }
        catch (Exception e) { Debug.LogWarning("[Replays] Could not delete: " + e.Message); }
        SetConfirm(false);
        Refresh();
        Select(Mathf.Clamp(selected, 0, Mathf.Max(0, replays.Count - 1)));
    }

    void Watch()
    {
        var info = replays[selected];
        if (!SimFingerprint.CanPlay(info.Header)) return;
        FightLaunch.StartReplay(info.FilePath);
        LoadScene(fightSceneName);
    }

    void LoadScene(string sceneName)
    {
        if (!Application.CanStreamedLevelBeLoaded(sceneName))
        {
            Debug.LogError($"[Replays] Scene '{sceneName}' is not in the build settings.");
            confirm.text = $"SCENE '{sceneName.ToUpperInvariant()}' IS NOT IN THE BUILD SETTINGS";
            hint.gameObject.SetActive(false);
            return;
        }
        busy = true;
        SceneManager.LoadScene(sceneName);
    }
}
