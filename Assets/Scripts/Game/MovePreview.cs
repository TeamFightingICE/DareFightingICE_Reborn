// MovePreview.cs

using System.Collections.Generic;
using DFIR.Core;
using DFIR.Core.Sim;
using UnityEngine;

namespace DFIR.Game
{
    public sealed class MovePreview
    {
        const double TickSeconds = 1.0 / SimConstants.FramesPerSecond;
        const int PauseBetweenLoops = 20;
        const float SubToUnits = 1f / 10000f;
        const float ViewHeightPx = 560f;
        const float GroundMarginPx = 40f;
        readonly GameObject root;
        readonly Camera cam;
        readonly Texture2D texture;
        readonly Sprite white;
        readonly DfiFighterView fighter;
        readonly SpriteRenderer projectile, ground, upper;
        readonly List<SimBox> boxes = new List<SimBox>(16);
        readonly List<SpriteRenderer> debugPool = new List<SpriteRenderer>();

        FightGame game;
        byte[] start;
        ushort[] script = new ushort[0];
        int scriptPos;
        double accumulator;
        int character = -1, move = -1;

        public bool ShowHitboxes;

        public MovePreview(Transform parent, Rect viewport)
        {
            root = new GameObject("MovePreview");
            root.transform.SetParent(parent, false);

            var camGo = new GameObject("PreviewCamera");
            camGo.transform.SetParent(root.transform, false);
            cam = camGo.AddComponent<Camera>();
            cam.rect = viewport;
            cam.depth = 10;
            cam.orthographic = true;
            cam.orthographicSize = ViewHeightPx * 0.005f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.16f, 0.17f, 0.21f);
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100f;

            texture = new Texture2D(1, 1, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            texture.SetPixel(0, 0, Color.white);
            texture.Apply();
            white = Sprite.Create(texture, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f), 1f, 0, SpriteMeshType.FullRect);

            ground = NewRenderer("Ground", -20);
            ground.color = new Color(0.45f, 0.47f, 0.53f);
            fighter = new DfiFighterView(root.transform, white, "Fighter", UiKit.P1Color, Color.white, -10, 0);
            projectile = NewRenderer("Projectile", 20);
            projectile.color = new Color(0.45f, 0.8f, 1f);
            upper = NewRenderer("Upper", 21);
            upper.enabled = false;

            root.SetActive(false);
        }

        public void SetVisible(bool visible) => root.SetActive(visible);

        public void SetViewport(Rect viewport)
        {
            if (cam.rect != viewport) cam.rect = viewport;
        }

        public void Play(int characterId, int moveId)
        {
            if (characterId == character && moveId == move && game != null) return;
            character = characterId;
            move = moveId;
            game = FightGame.Create(new MatchSettings(1, characterId, characterId, 0, SimConstants.MaxMeter));
            while (game.State.Phase != MatchPhase.Fighting) game.Step(0, 0);
            start = game.SaveState();
            script = MoveDemo.Build(Characters.Get(characterId), moveId);
            scriptPos = 0;
            accumulator = 0;
        }

        public void Tick()
        {
            if (game == null || !root.activeSelf) return;
            accumulator += Time.unscaledDeltaTime;
            if (accumulator > 4 * TickSeconds) accumulator = 4 * TickSeconds;
            while (accumulator >= TickSeconds)
            {
                accumulator -= TickSeconds;
                game.Step(scriptPos < script.Length ? script[scriptPos] : (ushort)0, 0);
                if (++scriptPos >= script.Length + PauseBetweenLoops)
                {
                    game.LoadState(start);
                    scriptPos = 0;
                }
            }
            Render(game.State);
        }

        void Render(GameState s)
        {
            var f = s.Fighters[0];
            boxes.Clear();
            FightGame.CollectBoxes(s, 0, boxes);
            float x = f.X * SubToUnits + f.Facing * 1.0f;
            float halfH = ViewHeightPx * 0.005f;
            cam.transform.position = new Vector3(x, halfH - GroundMarginPx * 0.01f, -10f);
            ground.transform.localPosition = new Vector3(x, -0.2f, 0f);
            ground.transform.localScale = new Vector3(20f, 0.4f, 1f);

            fighter.Render(f, boxes, s.Frame, true);
            FightView.RenderUpper(DfiSprites.Upper(f, out var upperPos, out float upperFacing), upper, upperPos, upperFacing);

            var p = s.Projectiles[0];
            projectile.enabled = p.Active;
            var pm = p.Active ? Characters.Get(f.CharacterId).GetMove(p.MoveId) : null;
            var fx = pm != null ? DfiSprites.Effect(pm.MeterCost > 0 ? "super" : "fireball") : null;
            if (p.Active && fx != null && fx.Length > 0)
            {
                projectile.sprite = fx[(p.Age / 4) % fx.Length];
                projectile.color = Color.white;
                projectile.transform.localPosition = new Vector3(p.X * SubToUnits, p.Y * SubToUnits, 0f);
                projectile.transform.localScale = new Vector3(p.Facing, 1f, 1f);
                projectile.transform.localRotation = Quaternion.identity;
            }
            else if (p.Active)
            {
                projectile.sprite = white;
                projectile.color = new Color(0.45f, 0.8f, 1f);
                Box hit = Box.Empty;
                for (int i = 0; i < boxes.Count; i++)
                    if (boxes[i].Type == BoxType.Projectile) { hit = boxes[i].Box; break; }
                float w = hit.IsEmpty ? 0.3f : hit.Width * SubToUnits;
                float h = hit.IsEmpty ? 0.3f : hit.Height * SubToUnits;
                float pulse = 1f + 0.12f * Mathf.Sin(p.Age * 0.9f);
                projectile.transform.localPosition = new Vector3(p.X * SubToUnits, p.Y * SubToUnits, 0f);
                projectile.transform.localScale = new Vector3(w * pulse, h * pulse, 1f);
                projectile.transform.localRotation = Quaternion.Euler(0, 0, p.Age * 12f);
            }

            int used = 0;
            if (ShowHitboxes)
            {
                for (int i = 0; i < boxes.Count; i++)
                {
                    if (used == debugPool.Count) debugPool.Add(NewRenderer("DebugBox", 50));
                    var r = debugPool[used++];
                    Box b = boxes[i].Box;
                    r.enabled = true;
                    r.color = BoxColor(boxes[i].Type);
                    r.transform.localPosition = new Vector3(b.CenterX * SubToUnits, b.CenterY * SubToUnits, 0f);
                    r.transform.localScale = new Vector3(b.Width * SubToUnits, b.Height * SubToUnits, 1f);
                }
            }
            for (int i = used; i < debugPool.Count; i++) debugPool[i].enabled = false;
        }

        static Color BoxColor(BoxType Type)
        {
            switch (Type)
            {
                case BoxType.Push: return new Color(1f, 1f, 1f, 0.18f);
                case BoxType.Hurt: return new Color(0.2f, 1f, 0.3f, 0.35f);
                case BoxType.Hit: return new Color(1f, 0.1f, 0.1f, 0.55f);
                case BoxType.Throw: return new Color(1f, 0.2f, 1f, 0.5f);
                default: return new Color(1f, 0.6f, 0f, 0.5f);
            }
        }

        SpriteRenderer NewRenderer(string name, int order)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root.transform, false);
            var r = go.AddComponent<SpriteRenderer>();
            r.sprite = white;
            r.sortingOrder = order;
            return r;
        }

        public void Destroy()
        {
            Object.Destroy(root);
            Object.Destroy(white);
            Object.Destroy(texture);
        }

    }
}