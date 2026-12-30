// MainMenu.cs

using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.InputSystem;

public class FightingGameMainMenu : MonoBehaviour
{
    [Header("Title")]
    public string gameTitle = "DareFightingICE Reborn";
    public string pressHint = "UP / DOWN TO SELECT    ENTER TO CONFIRM";

    [Header("Scenes (must be added to Build Settings / Build Profiles)")]
    [Tooltip("Scene loaded by START GAME (e.g. character select).")]
    public string startGameScene = "CharacterSelect";
    [Tooltip("Leave empty to show the built-in text panel instead.")]
    public string replaysSceneName = "Replays";
    [Tooltip("Scene loaded by ONLINE (host / join a rollback match).")]
    public string onlineSceneName = "Online";
    [Tooltip("Scene started straight away by the -netplay / -synctest command line (standalone builds start here).")]
    public string fightSceneName = "Fight";

    [Header("Built-in panel text (used when the scene name above is empty)")]
    [TextArea(3, 10)]
    public string replaysText = "NO REPLAYS SAVED YET";

    [Header("Look")]
    [Tooltip("Optional. Leave empty to use Times New Roman (shared with every other screen).")]
    public TMP_FontAsset font;
    public Color backgroundColor = Color.black;
    public Color titleColor = Color.white;
    public Color normalColor = new Color(0.55f, 0.55f, 0.6f, 1f);
    [Tooltip("Color of the selected option.")]
    public Color highlightColor = Color.white;
    public float titleFontSize = 120f;
    public float optionFontSize = 60f;
    public float optionSpacing = 100f;
    public float selectedScale = 1.15f;

    [Header("Audio (optional)")]
    public AudioClip moveSound;
    public AudioClip confirmSound;
    public AudioClip backSound;

    enum Option { StartGame, Training, Online, Replays, ExitGame }

    static readonly string[] Labels = { "START GAME", "TRAINING", "ONLINE", "REPLAYS", "EXIT GAME" };

    const float InitialRepeatDelay = 0.4f;
    const float RepeatInterval = 0.12f;

    TextMeshProUGUI[] optionTexts;
    GameObject menuRoot;
    GameObject panelRoot;
    TextMeshProUGUI panelTitle;
    TextMeshProUGUI panelBody;
    TextMeshProUGUI panelBack;
    AudioSource audioSource;

    int selected;
    int heldDirection;
    float nextRepeatTime;
    bool busy;
    bool panelOpen;

    void Awake()
    {
        Time.timeScale = 1f;
        audioSource = gameObject.AddComponent<AudioSource>();
        audioSource.playOnAwake = false;

        EnsureEventSystem();
        BuildUI();
        SetSelected(0, playSound: false);

        if (DFIR.Game.FightLaunch.TryReadCommandLine(out string cmdError)) LoadScene(fightSceneName);
        else if (cmdError != null) OpenPanel("COMMAND LINE", cmdError);
    }

    void Update()
    {
        for (int i = 0; i < optionTexts.Length; i++)
        {
            bool isSel = i == selected;
            float target = isSel ? selectedScale : 1f;
            Transform t = optionTexts[i].transform;
            t.localScale = Vector3.Lerp(t.localScale, Vector3.one * target, Time.unscaledDeltaTime * 15f);

            if (isSel && !busy)
            {
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 6f);
                optionTexts[i].color = Color.Lerp(highlightColor, Color.white, pulse * 0.3f);
            }
        }

        if (busy) return;

        if (panelOpen)
        {
            if (BackPressed() || ConfirmPressed()) ClosePanel();
            return;
        }

        HandleNavigation();

        if (ConfirmPressed()) Confirm((Option)selected);
        else if (BackPressed()) SetSelected((int)Option.ExitGame);
    }

    //Navigation 

    void HandleNavigation()
    {
        int dir = ReadVertical();

        if (dir != 0)
        {
            if (dir != heldDirection)
            {
                Step(-dir);
                nextRepeatTime = Time.unscaledTime + InitialRepeatDelay;
            }
            else if (Time.unscaledTime >= nextRepeatTime)
            {
                Step(-dir);
                nextRepeatTime = Time.unscaledTime + RepeatInterval;
            }
        }
        heldDirection = dir;
    }

    void Step(int delta)
    {
        int count = optionTexts.Length;
        SetSelected((selected + delta + count) % count);
    }

    void SetSelected(int index, bool playSound = true)
    {
        if (playSound && index != selected) Play(moveSound);
        selected = index;
        for (int i = 0; i < optionTexts.Length; i++)
            optionTexts[i].color = i == selected ? highlightColor : normalColor;
    }

    void Confirm(Option option)
    {
        Play(confirmSound);
        switch (option)
        {
            case Option.StartGame:
                DFIR.Game.FightLaunch.SelectForTraining = false;
                StartCoroutine(FlashThen(() => LoadScene(startGameScene)));
                break;

            case Option.Training:   // the same character select scene, in its training layout
                DFIR.Game.FightLaunch.SelectForTraining = true;
                StartCoroutine(FlashThen(() => LoadScene(startGameScene)));
                break;

            case Option.Online:
                StartCoroutine(FlashThen(() => LoadScene(onlineSceneName)));
                break;

            case Option.Replays:
                if (string.IsNullOrEmpty(replaysSceneName))
                    StartCoroutine(FlashThen(() => OpenPanel("REPLAYS", replaysText)));
                else
                    StartCoroutine(FlashThen(() => LoadScene(replaysSceneName)));
                break;

            case Option.ExitGame:
                StartCoroutine(FlashThen(QuitGame));
                break;
        }
    }

    IEnumerator FlashThen(System.Action action)
    {
        busy = true;
        TextMeshProUGUI txt = optionTexts[selected];
        for (int i = 0; i < 6; i++)
        {
            txt.color = (i % 2 == 0) ? normalColor : highlightColor;
            yield return new WaitForSecondsRealtime(0.05f);
        }
        txt.color = highlightColor;
        busy = false;
        action();
    }

    void LoadScene(string sceneName)
    {
        if (string.IsNullOrEmpty(sceneName) || !Application.CanStreamedLevelBeLoaded(sceneName))
        {
            Debug.LogError($"[MainMenu] Scene '{sceneName}' not found. Add it to Build Settings and check the name on the FightingGameMainMenu component.");
            OpenPanel("SCENE NOT FOUND", $"'{sceneName}' IS NOT IN THE BUILD SETTINGS");
            return;
        }
        busy = true;
        SceneManager.LoadScene(sceneName);
    }

    void QuitGame()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    void OpenPanel(string title, string body)
    {
        panelTitle.text = title;
        panelBody.text = body;
        menuRoot.SetActive(false);
        panelRoot.SetActive(true);
        panelOpen = true;
    }

    void ClosePanel()
    {
        Play(backSound);
        panelRoot.SetActive(false);
        menuRoot.SetActive(true);
        panelOpen = false;
        heldDirection = 0;
    }

    void Play(AudioClip clip)
    {
        if (clip != null) audioSource.PlayOneShot(clip);
    }

    static int ReadVertical() => DFIR.Game.MenuNav.ReadVertical();
    static bool ConfirmPressed()
    {
        if (DFIR.Game.MenuNav.ConfirmPressed()) return true;
        var pads = Gamepad.all;
        for (int i = 0; i < pads.Count; i++)
            if (pads[i].startButton.wasPressedThisFrame) return true;
        return false;
    }

    static bool BackPressed() => DFIR.Game.MenuNav.BackPressed();

    static void EnsureEventSystem() => DFIR.Game.UiKit.EnsureEventSystem();

    void BuildUI()
    {
        // Canvas
        var canvasGO = new GameObject("MainMenuCanvas", typeof(RectTransform));
        canvasGO.transform.SetParent(transform, false);
        var canvas = canvasGO.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGO.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        canvasGO.AddComponent<GraphicRaycaster>();

        var bg = new GameObject("Background", typeof(RectTransform)).AddComponent<Image>();
        bg.transform.SetParent(canvasGO.transform, false);
        Stretch(bg.rectTransform);
        bg.color = backgroundColor;
        bg.raycastTarget = false;

        menuRoot = CreateContainer("Menu", canvasGO.transform);

        var title = CreateText("Title", menuRoot.transform, gameTitle, titleFontSize, new Vector2(0, 300), new Vector2(1800, 200));
        title.color = titleColor;
        title.raycastTarget = false;

        optionTexts = new TextMeshProUGUI[Labels.Length];
        float startY = 80f;
        for (int i = 0; i < Labels.Length; i++)
        {
            var t = CreateText(Labels[i], menuRoot.transform, Labels[i], optionFontSize,
                               new Vector2(0, startY - i * optionSpacing), new Vector2(900, optionSpacing * 0.9f));
            optionTexts[i] = t;

            int index = i;
            var item = t.gameObject.AddComponent<MenuTextItem>();
            item.onHover = () => { if (!busy && !panelOpen) SetSelected(index); };
            item.onClick = () => { if (!busy && !panelOpen) { SetSelected(index, false); Confirm((Option)index); } };
        }

        var hint = CreateText("Hint", menuRoot.transform, pressHint, 28, new Vector2(0, -440), new Vector2(1800, 60));

        var version = CreateText("Version", menuRoot.transform, "v" + DFIR.Core.Sim.FightGame.DFIRVersion, 24, new Vector2(820, -500), new Vector2(240, 40));
        version.alignment = TextAlignmentOptions.Right;
        version.rectTransform.anchorMin = version.rectTransform.anchorMax = version.rectTransform.pivot = new Vector2(1f, 0f);
        version.rectTransform.anchoredPosition = new Vector2(-20f, 20f);
        version.color = normalColor;
        version.raycastTarget = false;
        hint.color = normalColor;
        hint.raycastTarget = false;
        panelRoot = CreateContainer("InfoPanel", canvasGO.transform);

        panelTitle = CreateText("PanelTitle", panelRoot.transform, "", 80, new Vector2(0, 380), new Vector2(1800, 120));
        panelTitle.color = highlightColor;
        panelTitle.raycastTarget = false;

        panelBody = CreateText("PanelBody", panelRoot.transform, "", 40, new Vector2(0, 0), new Vector2(1500, 600));
        panelBody.color = titleColor;
        panelBody.alignment = TextAlignmentOptions.Center;
        panelBody.raycastTarget = false;

        panelBack = CreateText("Back", panelRoot.transform, "BACK", optionFontSize, new Vector2(0, -400), new Vector2(400, 90));
        panelBack.color = highlightColor;
        var backItem = panelBack.gameObject.AddComponent<MenuTextItem>();
        backItem.onClick = () => { if (panelOpen) ClosePanel(); };

        panelRoot.SetActive(false);
    }

    GameObject CreateContainer(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        Stretch((RectTransform)go.transform);
        return go;
    }

    TextMeshProUGUI CreateText(string name, Transform parent, string content, float size, Vector2 pos, Vector2 boxSize)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var t = go.AddComponent<TextMeshProUGUI>();
        if (font != null) t.font = font;
        else DFIR.Game.UiKit.ApplyFont(t);
        t.text = content;
        t.fontSize = size;
        if (font != null) t.fontStyle = FontStyles.Bold;
        t.alignment = TextAlignmentOptions.Center;
        t.color = normalColor;

        RectTransform rt = t.rectTransform;
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = boxSize;
        rt.anchoredPosition = pos;
        return t;
    }

    static void Stretch(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }
}