// DfiFighterView.cs

using System.Collections.Generic;
using DFIR.Core;
using DFIR.Core.Sim;
using UnityEngine;

namespace DFIR.Game
{
    public sealed class DfiFighterView
    {
        const float SubToUnits = 1f / 10000f;

        readonly Transform root;
        readonly SpriteRenderer body, shadow;
        readonly FighterSprite fallback;
        readonly int sortFighter;
        Color tint;

        public DfiFighterView(Transform parent, Sprite white, string name, Color placeholderColor, Color tint, int sortShadow, int sortFighter)
        {
            root = new GameObject(name).transform;
            root.SetParent(parent, false);
            this.tint = tint;
            this.sortFighter = sortFighter;

            var shadowGo = new GameObject("Shadow");
            shadowGo.transform.SetParent(root, false);
            shadow = shadowGo.AddComponent<SpriteRenderer>();
            shadow.sprite = white;
            shadow.sortingOrder = sortShadow;
            shadow.color = new Color(0f, 0f, 0f, 0.3f);

            var bodyGo = new GameObject("Sprite");
            bodyGo.transform.SetParent(root, false);
            body = bodyGo.AddComponent<SpriteRenderer>();
            body.sortingOrder = sortFighter;

            fallback = new FighterSprite(root, white, placeholderColor, "Placeholder", sortShadow, sortFighter);
        }

        public void SetTint(Color c) => tint = c;

        public void Render(Fighter f, List<SimBox> boxes, int frame, bool inFront)
        {
            var def = Characters.Get(f.CharacterId);
            Sprite image = null;
            if (DfiSprites.HasSprites(def))
            {
                string motion = DfiSprites.MotionFor(f, def, out int elapsed, out bool clamp);
                if (f.Action == FighterAction.WalkBackward)
                {
                    var walk = def.Animation(motion);
                    int n = walk != null && walk.Frames > 0 ? walk.Frames : 1;
                    elapsed = n - 1 - elapsed % n;
                }
                image = DfiSprites.Frame(def, motion, elapsed, clamp);
            }

            bool sprites = image != null;
            fallback.SetVisible(!sprites);
            body.enabled = sprites;
            shadow.enabled = sprites;
            if (!sprites)
            {
                fallback.Render(f, boxes, frame);
                return;
            }

            body.sprite = image;
            body.sortingOrder = sortFighter + (inFront ? 2 : 0);

            body.transform.localPosition = new Vector3(f.X * SubToUnits, f.Y * SubToUnits, 0f);
            body.transform.localScale = new Vector3(f.Facing >= 0 ? 1f : -1f, 1f, 1f);

            Color c = tint;
            if (f.IsKO) c *= new Color(0.6f, 0.6f, 0.65f, 1f);
            else if (f.Action == FighterAction.Hitstun || f.Action == FighterAction.BeingThrown)
                c = (frame / 3) % 2 == 0 ? Color.Lerp(c, new Color(1f, 0.55f, 0.5f), 0.6f) : c;
            else if (f.Action == FighterAction.Parry)
                c = f.ActionFrame <= SimConstants.ParryWindowFrames ? Color.Lerp(c, new Color(0.55f, 0.85f, 1f), 0.55f)
                                                              : Color.Lerp(c, new Color(0.45f, 0.45f, 0.5f), 0.5f);
            else if (f.Action == FighterAction.Blockstun) c = Color.Lerp(c, new Color(0.7f, 0.85f, 1f), 0.35f);
            body.color = c;

            float air = Mathf.Clamp01(f.Y * SubToUnits / 2.5f);
            shadow.transform.localPosition = new Vector3(f.X * SubToUnits, 0.02f, 0f);
            shadow.transform.localScale = new Vector3(0.7f * (1f - 0.5f * air), 0.06f, 1f);
        }
    }
}