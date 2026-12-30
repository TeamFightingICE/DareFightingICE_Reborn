// UiKit.cs

using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.InputSystem.UI;

namespace DFIR.Game
{
    public static class UiKit
    {
        public static readonly Color Gold = new Color(1f, 0.8f, 0.15f, 1f);

        public static readonly Color Highlight = Color.white;

        static TMP_FontAsset font;
        static bool fontTried;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { font = null; fontTried = false; }

        public static TMP_FontAsset Font
        {
            get
            {
                if (!fontTried)
                {
                    fontTried = true;
                    try { font = TMP_FontAsset.CreateFontAsset("Times New Roman", "Bold", 90); }
                    catch (System.Exception e) { Debug.LogWarning("[UiKit] Times New Roman not available: " + e.Message); }
                    if (font == null) Debug.LogWarning("[UiKit] Times New Roman not found; using the default TMP font.");
                }
                return font;
            }
        }

        public static void ApplyFont(TMP_Text text)
        {
            var f = Font;
            if (f != null)
            {
                text.font = f;
                text.fontStyle = FontStyles.Normal;
            }
            else text.fontStyle = FontStyles.Bold;
        }

        public static readonly Color Dim = new Color(0.55f, 0.55f, 0.6f, 1f);
        public static readonly Color P1Color = new Color(0.25f, 0.55f, 1f, 1f);
        public static readonly Color P2Color = new Color(1f, 0.3f, 0.25f, 1f);

        public static void EnsureEventSystem()
        {
            if (Object.FindAnyObjectByType<EventSystem>() != null) return;
            var es = new GameObject("EventSystem", typeof(EventSystem));
            es.AddComponent<InputSystemUIInputModule>();
        }

        public static Canvas CreateCanvas(string name, Transform parent, int sortingOrder = 0)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;
            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            go.AddComponent<GraphicRaycaster>();
            return canvas;
        }

        public static RectTransform CreateContainer(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            Stretch(rt);
            return rt;
        }

        public static TextMeshProUGUI CreateText(string name, Transform parent, string content, float size,
                                                Vector2 anchor, Vector2 pos, Vector2 boxSize,
                                                TextAlignmentOptions align = TextAlignmentOptions.Center)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var t = go.AddComponent<TextMeshProUGUI>();
            t.text = content;
            t.fontSize = size;
            ApplyFont(t);
            t.alignment = align;
            t.color = Color.white;
            t.raycastTarget = false;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            RectTransform rt = t.rectTransform;
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = boxSize;
            rt.anchoredPosition = pos;
            return t;
        }

        public static Image CreateImage(string name, Transform parent, Color color, Vector2 anchor, Vector2 pos, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            RectTransform rt = img.rectTransform;
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = size;
            rt.anchoredPosition = pos;
            return img;
        }

        public static Image CreateFullscreenImage(string name, Transform parent, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            Stretch(img.rectTransform);
            return img;
        }

        public static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        public static void SetText(TextMeshProUGUI t, string value)
        {
            if (t.text != value)
                t.text = value;
        }
    }
}