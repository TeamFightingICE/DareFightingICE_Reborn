// MenuList.cs 

using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace DFIR.Game
{
    public sealed class MenuList
    {
        readonly List<TextMeshProUGUI> items = new List<TextMeshProUGUI>();
        readonly List<Action> actions = new List<Action>();
        readonly MenuNav nav = new MenuNav();
        readonly RectTransform root;
        readonly float fontSize, spacing;
        int selected;
        public RectTransform Root => root;
        public bool Visible => root.gameObject.activeSelf;

        public MenuList(Transform parent, string name, float fontSize = 54f, float spacing = 84f)
        {
            root = UiKit.CreateContainer(name, parent);
            this.fontSize = fontSize;
            this.spacing = spacing;
            root.gameObject.SetActive(false);
        }

        public void SetOptions(float startY, params (string label, Action action)[] options)
        {
            foreach (var t in items) UnityEngine.Object.Destroy(t.gameObject);
            items.Clear();
            actions.Clear();
            for (int i = 0; i < options.Length; i++)
            {
                var t = UiKit.CreateText(options[i].label, root, options[i].label, fontSize,
                                         new Vector2(0.5f, 0.5f), new Vector2(0, startY - i * spacing), new Vector2(900, spacing * 0.9f));
                t.raycastTarget = true;
                int index = i;
                var item = t.gameObject.AddComponent<MenuTextItem>();
                item.onHover = () => Select(index);
                item.onClick = () => { Select(index); Activate(); };
                items.Add(t);
                actions.Add(options[i].action);
            }
            Select(0);
        }

        public void Show(bool visible)
        {
            root.gameObject.SetActive(visible);
            nav.Reset();
            if (visible) Select(0);
        }

        public void Tick()
        {
            if (!Visible || items.Count == 0) return;
            int step = nav.ReadStep();
            if (step != 0) Select((selected + step + items.Count) % items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                float target = i == selected ? 1.15f : 1f;
                Transform tr = items[i].transform;
                tr.localScale = Vector3.Lerp(tr.localScale, Vector3.one * target, Time.unscaledDeltaTime * 15f);
            }
            if (MenuNav.ConfirmPressed()) Activate();
        }

        void Select(int index)
        {
            selected = index;
            for (int i = 0; i < items.Count; i++)
            {
                items[i].color = i == selected ? UiKit.Highlight : UiKit.Dim;
            }
        }

        void Activate()
        {
            if (selected >= 0 && selected < actions.Count)
                actions[selected]?.Invoke();
        }
    }
}