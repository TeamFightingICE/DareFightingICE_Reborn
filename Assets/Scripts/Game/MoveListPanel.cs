// MoveListPanel.cs

using System;
using System.Collections.Generic;
using DFIR.Core.Sim;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DFIR.Game
{
    public sealed class MoveListPanel
    {
        const float RowSpacing = 38f;
        const float FirstRowY = 250f;
        const int VisibleMoves = 14;
        const float NameLeft = -880f, NameWidth = 400f;
        const float InputLeft = -460f, InputWidth = 560f;
        const float PreviewCenterX = 520f, PreviewCenterY = 60f, PreviewSize = 600f;

        static readonly Rect PreviewViewport = new Rect((PreviewCenterX - PreviewSize * 0.5f + 960f) / 1920f,
                                                        (PreviewCenterY - PreviewSize * 0.5f + 540f) / 1080f,
                                                        PreviewSize / 1920f, PreviewSize / 1080f);
        static float NameX => NameLeft + NameWidth * 0.5f;
        static float InputX => InputLeft + InputWidth * 0.5f;
        readonly RectTransform root;
        readonly MovePreview preview;
        readonly MenuNav nav = new MenuNav();
        readonly List<TextMeshProUGUI> nameTexts = new List<TextMeshProUGUI>();
        readonly List<TextMeshProUGUI> inputTexts = new List<TextMeshProUGUI>();
        readonly TextMeshProUGUI characterText, characterLabel, backText, moveName, frameData;
        readonly RectTransform previewArea;
        readonly Vector3[] corners = new Vector3[4];

        int character;
        int selected;
        int previewMove;
        int scroll;

        Action onClose;

        public bool IsOpen => root.gameObject.activeSelf;

        public MoveListPanel(Transform canvas, Transform worldParent)
        {
            root = UiKit.CreateContainer("MoveListPanel", canvas);
            UiKit.CreateText("Title", root, "MOVE LIST", 80, new Vector2(0.5f, 1f), new Vector2(0, -80f), new Vector2(1800, 110));

            characterLabel = UiKit.CreateText("CharacterLabel", root, "CHARACTER", 38, new Vector2(0.5f, 0.5f),
                                  new Vector2(NameX, 360f), new Vector2(NameWidth, 50f), TextAlignmentOptions.Left);
            characterText = UiKit.CreateText("Character", root, "", 38, new Vector2(0.5f, 0.5f),
                                             new Vector2(InputX, 360f), new Vector2(InputWidth, 50f), TextAlignmentOptions.Left);
            Hoverable(characterLabel, 0);
            Hoverable(characterText, 0);

            var moveHeader = UiKit.CreateText("MoveHeader", root, "MOVE", 24, new Vector2(0.5f, 0.5f),
                                                   new Vector2(NameX, 300f), new Vector2(NameWidth, 34f), TextAlignmentOptions.Left);
            var inputHeader = UiKit.CreateText("InputHeader", root, "INPUT", 24, new Vector2(0.5f, 0.5f),
                                               new Vector2(InputX, 300f), new Vector2(InputWidth, 34f), TextAlignmentOptions.Left);
            moveHeader.color = inputHeader.color = UiKit.Dim;
            UiKit.CreateImage("HeaderLine", root, new Color(1f, 1f, 1f, 0.25f), new Vector2(0.5f, 0.5f),
                              new Vector2((NameLeft + InputLeft + InputWidth) * 0.5f, 280f), new Vector2(InputLeft + InputWidth - NameLeft, 2f));
            backText = UiKit.CreateText("Back", root, "BACK", 38, new Vector2(0.5f, 0.5f),
                                        new Vector2(NameX, FirstRowY - VisibleMoves * RowSpacing - 30f), new Vector2(NameWidth, 50f),
                                        TextAlignmentOptions.Left);

            // Create the preview area for the move animation and hitboxes
            previewArea = UiKit.CreateContainer("PreviewArea", root);
            previewArea.anchorMin = previewArea.anchorMax = new Vector2(0.5f, 0.5f);
            previewArea.sizeDelta = new Vector2(PreviewSize, PreviewSize);
            previewArea.anchoredPosition = new Vector2(PreviewCenterX, PreviewCenterY);

            float below = PreviewCenterY - PreviewSize * 0.5f;
            moveName = UiKit.CreateText("MoveName", root, "", 32, new Vector2(0.5f, 0.5f),
                                        new Vector2(PreviewCenterX, below - 34f), new Vector2(760f, 44f));
            frameData = UiKit.CreateText("FrameData", root, "", 24, new Vector2(0.5f, 0.5f),
                                         new Vector2(PreviewCenterX, below - 92f), new Vector2(760f, 76f));
            frameData.textWrappingMode = TextWrappingModes.Normal;
            frameData.lineSpacing = 10f;
            var legend = UiKit.CreateText("Buttons", root,
                "PUNCH  /  KICK  /  SUPER  /  PARRY\nWASD KEYS: J  K  U  I      ARROW KEYS: NUM 1  2  4  5      PAD: X  A  Y  B", 20,
                new Vector2(0.5f, 0.5f), new Vector2(PreviewCenterX, below - 165f), new Vector2(820f, 60f));
            legend.textWrappingMode = TextWrappingModes.Normal;
            legend.lineSpacing = 10f;
            legend.color = UiKit.Dim;

            var hint = UiKit.CreateText("Hint", root, "UP / DOWN  CHOOSE MOVE        LEFT / RIGHT  CHANGE CHARACTER        F1  HITBOXES        ESC  BACK", 26,
                                        new Vector2(0.5f, 0f), new Vector2(0, 45f), new Vector2(1800, 44f));
            hint.color = UiKit.Dim;

            preview = new MovePreview(worldParent, PreviewViewport);
            root.gameObject.SetActive(false);
        }
        int MoveCount => Characters.Get(character).MoveCount;
        int BackIndex => MoveCount + 1;

        public void Open(int characterId, Action closed)
        {
            onClose = closed;
            character = Characters.IsValid(characterId) ? characterId : 0;
            selected = 1;
            previewMove = 0;
            root.gameObject.SetActive(true);
            preview.SetVisible(true);
            nav.Reset();
            BuildMoveRows();
            Refresh();
            Canvas.ForceUpdateCanvases();
            UpdateViewport();
        }

        public void Close()
        {
            root.gameObject.SetActive(false);
            preview.SetVisible(false);
            onClose?.Invoke();
        }

        public void Destroy() => preview.Destroy();

        void BuildMoveRows()
        {
            foreach (var t in nameTexts) UnityEngine.Object.Destroy(t.gameObject);
            foreach (var t in inputTexts) UnityEngine.Object.Destroy(t.gameObject);
            nameTexts.Clear();
            inputTexts.Clear();

            var def = Characters.Get(character);
            for (int id = 0; id < def.MoveCount; id++)
            {
                var n = UiKit.CreateText("Move" + id, root, MoveDemo.DisplayName(def, id), 26, new Vector2(0.5f, 0.5f),
                                         new Vector2(NameX, FirstRowY), new Vector2(NameWidth, RowSpacing), TextAlignmentOptions.Left);
                var i = UiKit.CreateText("Input" + id, root, MoveDemo.InputText(def, id), 22, new Vector2(0.5f, 0.5f),
                                         new Vector2(InputX, FirstRowY), new Vector2(InputWidth, RowSpacing), TextAlignmentOptions.Left);
                i.enableAutoSizing = true;
                i.fontSizeMin = 12f;
                i.fontSizeMax = 22f;
                Hoverable(n, id + 1);
                Hoverable(i, id + 1);
                nameTexts.Add(n);
                inputTexts.Add(i);
            }
            scroll = 0;
            LayoutRows();
            Hoverable(backText, -1);
        }

        void Hoverable(TextMeshProUGUI t, int index)
        {
            t.raycastTarget = true;
            if (!t.TryGetComponent(out MenuTextItem item)) item = t.gameObject.AddComponent<MenuTextItem>();
            item.onHover = () => Select(index < 0 ? BackIndex : index);
            item.onClick = () => { Select(index < 0 ? BackIndex : index); Confirm(); };
        }

        public void Tick()
        {
            if (!IsOpen) return;
            if (MenuNav.BackPressed()) { Close(); return; }
            var kb = Keyboard.current;
            if (kb != null && kb.f1Key.wasPressedThisFrame) preview.ShowHitboxes = !preview.ShowHitboxes;
            int step = nav.ReadStep();
            if (step != 0) Select(((selected + step) % (BackIndex + 1) + BackIndex + 1) % (BackIndex + 1));
            int change = nav.ReadHorizontalStep();
            if (change != 0) ChangeCharacter(change);
            if (MenuNav.ConfirmPressed()) Confirm();
            UpdateViewport();
            preview.Tick();
        }

        void UpdateViewport()
        {
            previewArea.GetWorldCorners(corners);
            float sw = Mathf.Max(1, Screen.width), sh = Mathf.Max(1, Screen.height);
            preview.SetViewport(new Rect(corners[0].x / sw, corners[0].y / sh,
                                         (corners[2].x - corners[0].x) / sw, (corners[2].y - corners[0].y) / sh));
        }


        void Confirm()
        {
            if (selected == BackIndex) Close();
            else if (selected == 0) ChangeCharacter(1);
        }

        void ChangeCharacter(int dir)
        {
            int count = Characters.Count;
            character = ((character + dir) % count + count) % count;
            previewMove = 0;
            if (selected != 0) selected = 1;
            BuildMoveRows();
            Refresh();
        }

        void Select(int index)
        {
            if (!IsOpen) return;
            selected = index;
            if (selected >= 1 && selected <= MoveCount) previewMove = selected - 1;
            Refresh();
        }


        void LayoutRows()
        {
            for (int id = 0; id < nameTexts.Count; id++)
            {
                int row = id - scroll;
                bool visible = row >= 0 && row < VisibleMoves;
                nameTexts[id].gameObject.SetActive(visible);
                inputTexts[id].gameObject.SetActive(visible);
                if (!visible) continue;
                float y = FirstRowY - row * RowSpacing;
                nameTexts[id].rectTransform.anchoredPosition = new Vector2(NameX, y);
                inputTexts[id].rectTransform.anchoredPosition = new Vector2(InputX, y);
            }
        }

        void Refresh()
        {
            if (selected >= 1 && selected <= MoveCount)
            {
                int id = selected - 1;
                int before = scroll;
                if (id < scroll) scroll = id;
                if (id >= scroll + VisibleMoves) scroll = id - VisibleMoves + 1;
                if (scroll != before) LayoutRows();
            }
            var def = Characters.Get(character);
            characterText.text = "<  " + def.Name + "  >";
            characterLabel.color = characterText.color = selected == 0 ? UiKit.Highlight : UiKit.Dim;
            for (int i = 0; i < nameTexts.Count; i++)
            {
                bool sel = selected == i + 1;
                bool playing = previewMove == i;
                nameTexts[i].color = sel ? UiKit.Highlight : playing ? new Color(0.8f, 0.8f, 0.82f) : UiKit.Dim;
                inputTexts[i].color = sel ? Color.white : UiKit.Dim;
            }
            backText.color = selected == BackIndex ? UiKit.Highlight : UiKit.Dim;


            preview.Play(character, previewMove);
            var m = def.GetMove(previewMove);

            int damage = m.Projectile != null ? m.Projectile.Damage : m.Damage;
            var guard = m.Projectile != null ? m.Projectile.Guard : m.Guard;
            moveName.text = MoveDemo.DisplayName(def, previewMove);

            frameData.text = $"STARTUP {m.FirstActiveFrame}     ACTIVE {m.Active}     RECOVERY {m.Recovery}" +
                 $"\nDAMAGE {damage}     GUARD {guard.ToString().ToUpperInvariant()}";

        }
    }
}