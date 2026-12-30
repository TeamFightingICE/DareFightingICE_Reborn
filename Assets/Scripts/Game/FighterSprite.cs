// FighterSprite.cs

using System.Collections.Generic;
using DFIR.Core.Sim;
using UnityEngine;

namespace DFIR.Game
{
    public sealed class FighterSprite
    {
        const float SubToUnits = 1f / 10000f;
        readonly Transform root;
        readonly SpriteRenderer body, head, eye, limb, shadow;
        readonly Color baseColor;

        public FighterSprite(Transform parent, Sprite white, Color color, string name, int sortShadow, int sortFighter)
        {
            root = new GameObject(name).transform;
            root.SetParent(parent, false);
            baseColor = color;
            shadow = Part("Shadow", white, sortShadow, new Color(0f, 0f, 0f, 0.35f));
            body = Part("Body", white, sortFighter, color);
            limb = Part("Limb", white, sortFighter + 1, Color.Lerp(color, Color.white, 0.35f));
            head = Part("Head", white, sortFighter + 2, Color.Lerp(color, Color.white, 0.2f));
            eye = Part("Eye", white, sortFighter + 3, new Color(0.05f, 0.05f, 0.08f));
        }

        SpriteRenderer Part(string name, Sprite sprite, int order, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root, false);
            var r = go.AddComponent<SpriteRenderer>();
            r.sprite = sprite;
            r.sortingOrder = order;
            r.color = color;
            return r;
        }

        public void SetVisible(bool visible)
        {
            if (root.gameObject.activeSelf != visible) root.gameObject.SetActive(visible);
        }

        public void Render(Fighter f, List<SimBox> boxes, int frame)
        {
            Box push = Box.Empty, hurtBody = Box.Empty, hurtLimb = Box.Empty;
            for (int i = 0; i < boxes.Count; i++)
            {
                switch (boxes[i].Type)
                {
                    case BoxType.Push: if (push.IsEmpty) push = boxes[i].Box; break;
                    case BoxType.Hurt:
                        if (hurtBody.IsEmpty) hurtBody = boxes[i].Box;
                        else if (hurtLimb.IsEmpty) hurtLimb = boxes[i].Box;
                        break;
                }
            }
            Box b = hurtBody.IsEmpty ? push : hurtBody;
            if (b.IsEmpty) b = new Box(f.X - 2500, f.Y, f.X + 2500, f.Y + 9000);

            bool lying = (f.Action == FighterAction.Knockdown || f.Action == FighterAction.KO) && f.Y == 0;
            float x = b.CenterX * SubToUnits;
            float w = b.Width * SubToUnits;
            float h = b.Height * SubToUnits;
            float bottom = b.Y0 * SubToUnits;
            if (lying)
            {
                float len = h;
                h = 0.28f;
                w = len;
                x = f.X * SubToUnits - f.Facing * len * 0.25f;
                bottom = 0f;
            }

            Color c = baseColor;
            if (f.IsKO) c = Color.Lerp(baseColor, Color.gray, 0.6f);
            else if (f.HitstunRemaining > 0 || f.Action == FighterAction.BeingThrown) c = (frame / 3) % 2 == 0 ? Color.white : baseColor;
            else if (f.BlockstunRemaining > 0) c = Color.Lerp(baseColor, new Color(0.6f, 0.95f, 1f), 0.6f);
            else if (f.Action == FighterAction.Win) c = Color.Lerp(baseColor, UiKit.Gold, 0.35f);
            body.color = c;

            float headH = lying ? h : h * 0.25f;
            float bodyH = lying ? h : h - headH;
            Set(body, x, bottom + bodyH * 0.5f, w, bodyH);
            float headW = lying ? h : w * 0.75f;
            float headX = lying ? x + f.Facing * (w * 0.5f + headW * 0.5f) : x + f.Facing * w * 0.1f;
            float headY = lying ? bottom + h * 0.5f : bottom + bodyH + headH * 0.5f;
            Set(head, headX, headY, headW, headH);
            head.color = Color.Lerp(c, Color.white, 0.2f);
            Set(eye, headX + f.Facing * headW * 0.25f, headY + headH * 0.1f, headW * 0.18f, headH * 0.18f);

            if (!hurtLimb.IsEmpty && !lying)
            {
                limb.enabled = true;
                Set(limb, hurtLimb.CenterX * SubToUnits, hurtLimb.CenterY * SubToUnits, hurtLimb.Width * SubToUnits, hurtLimb.Height * SubToUnits);
                limb.color = Color.Lerp(c, Color.white, 0.35f);
            }
            else limb.enabled = false;

            float air = Mathf.Clamp01(f.Y * SubToUnits / 1.5f);
            Set(shadow, f.X * SubToUnits, 0.02f, (lying ? w : w * 1.1f) * (1f - 0.5f * air), 0.05f);


        }

        static void Set(SpriteRenderer r, float x, float y, float w, float h)
        {
            r.transform.localPosition = new Vector3(x, y, 0f);
            r.transform.localScale = new Vector3(Mathf.Max(0.001f, w), Mathf.Max(0.001f, h), 1f);
        }
    }
}