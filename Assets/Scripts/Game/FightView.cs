// FightView.cs

using System.Collections.Generic;
using DFIR.Core;
using DFIR.Core.Sim;
using TMPro;
using UnityEngine;

namespace DFIR.Game
{
    public sealed class FightView
    {
        const float SubToUnits = 1f / 10000f;
        const float PxToUnits = 1f / 100f;
        const float ViewWidthUnits = SimConstants.CameraViewWidth * SubToUnits;
        const float ViewHeightUnits = SimConstants.CameraViewHeight * SubToUnits;
        const float CameraCenterY = 195f * PxToUnits;

        const int SortWall = -90, SortFloor = -50, SortShadow = -10;
        const int SortFighter = 0, SortProjectile = 20, SortSpark = 30, SortDebug = 50;

        readonly Transform root;
        readonly Camera cam;
        readonly Sprite white;
        readonly List<Texture2D> textures = new List<Texture2D>();
        readonly List<SimBox> boxes = new List<SimBox>(16);

        TextMeshPro distanceLabel;
        int shownDistance = -1;
        readonly DfiFighterView[] fighters = new DfiFighterView[2];
        readonly TMPro.TextMeshPro[] parryLabels = new TMPro.TextMeshPro[2];
        readonly float[] parryLabelTime = new float[2];
        readonly EffectSerial[] parrySerial = { new EffectSerial(), new EffectSerial() };
        readonly SpriteRenderer[] projectiles = new SpriteRenderer[2];
        readonly SpriteRenderer[] uppers = new SpriteRenderer[2];
        readonly List<SpriteRenderer> debugPool = new List<SpriteRenderer>();
        readonly Spark[] sparks = new Spark[12];
        readonly HitFx[] hitFx = new HitFx[8];
        int nextHitFx;
        int nextSpark;

        readonly EffectSerial[] hitSerial = { new EffectSerial(), new EffectSerial() };
        readonly EffectSerial clashSerial = new EffectSerial();
        int lastFrame = -1;
        float shake;
        float dt;

        const int MaxContinuousFrames = 64;

        public bool ShowHitboxes;

        public FightView(Transform parent, Camera camera)
        {
            root = new GameObject("FightView").transform;
            root.SetParent(parent, false);
            cam = camera;
            var tex = NewTexture(1, 1);
            tex.SetPixel(0, 0, Color.white);
            tex.Apply();
            white = Sprite.Create(tex, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f), 1f, 0, SpriteMeshType.FullRect);

            SetupCamera();
            BuildStage();
            fighters[0] = new DfiFighterView(root, white, "P1", UiKit.P1Color, Color.white, SortShadow, SortFighter);
            fighters[1] = new DfiFighterView(root, white, "P2", UiKit.P2Color, Color.white, SortShadow, SortFighter);
            for (int i = 0; i < 2; i++)
            {
                parryLabels[i] = NewLabel("Parry" + (i + 1), "PARRY!", 2.6f, new Color(0.5f, 0.80f, 1f));
                parryLabels[i].sortingOrder = SortSpark + 1;
                parryLabels[i].enabled = false;
            }
            for (int i = 0; i < 2; i++)
            {
                projectiles[i] = NewRenderer("Projectile" + (i + 1), white, SortProjectile);
                projectiles[i].color = ProjectileColor(i);
                projectiles[i].enabled = false;
                uppers[i] = NewRenderer("Upper" + (i + 1), white, SortProjectile + 1);
                uppers[i].enabled = false;
            }
            for (int i = 0; i < sparks.Length; i++)
            {
                sparks[i].Renderer = NewRenderer("Spark", white, SortSpark);
                sparks[i].Renderer.enabled = false;
            }
            for (int i = 0; i < hitFx.Length; i++)
            {
                hitFx[i].Renderer = NewRenderer("HitEffect", white, SortSpark + 2);
                hitFx[i].Renderer.enabled = false;
            }

        }

        public void Destroy()
        {
            if (root != null) Object.Destroy(root.gameObject);
            foreach (var t in textures) Object.Destroy(t);
            textures.Clear();
            if (white != null) Object.Destroy(white);
        }

        public void Render(GameState state, float dt)
        {
            this.dt = dt;
            DetectEffects(state);

            float camX = state.CameraX * SubToUnits;
            UpdateCamera(camX);
            UpdateStage(state);

            for (int i = 0; i < 2; i++)
            {
                boxes.Clear();
                FightGame.CollectBoxes(state, i, boxes);
                if (i == 1)
                    fighters[1].SetTint(state.Fighters[0].CharacterId == state.Fighters[1].CharacterId ? new Color(1f, 0.72f, 0.72f) : Color.white);
                fighters[i].Render(state.Fighters[i], boxes, state.Frame, AttackerInFront(state, i));
                RenderProjectile(state, i);
                RenderUpper(DfiSprites.Upper(state.Fighters[i], out var pos, out float facing), uppers[i], pos, facing);
            }

            UpdateSparks();
            RenderDebugBoxes(state);
        }

        void SetupCamera()
        {
            cam.orthographic = true;
            cam.backgroundColor = Color.white;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100f;

        }

        void UpdateCamera(float camX)
        {
            float aspect = cam.aspect > 0.01f ? cam.aspect : 16f / 9f;
            float size = ViewHeightUnits * 0.5f;
            if (aspect < ViewWidthUnits / ViewHeightUnits) size = ViewWidthUnits / aspect * 0.5f;
            cam.orthographicSize = size;

            Vector2 offset = Vector2.zero;
            if (shake > 0.001f && dt > 0f)
            {
                offset = new Vector2(Mathf.Sin(Time.unscaledTime * 90f), Mathf.Cos(Time.unscaledTime * 77f)) * shake;
                shake = Mathf.MoveTowards(shake, 0f, dt * 0.6f);
            }
            cam.transform.position = new Vector3(camX + offset.x, CameraCenterY + offset.y, -10f);
        }


        void BuildStage()
        {
            float stageW = SimConstants.StageWidth * SubToUnits;
            const float WallTop = 6.4f;
            const int MarkStep = 200;
            var major = new Color(0.72f, 0.74f, 0.78f);
            var minor = new Color(0.88f, 0.89f, 0.91f);
            int stagePx = SimConstants.StageWidth / SimConstants.SubPixelsPerPixel;
            int halfPx = stagePx / 2;
            float centerX = halfPx * PxToUnits;

            for (int d = 0; d < halfPx; d += MarkStep / 2)
            {
                bool isMajor = d % MarkStep == 0;
                for (int side = -1; side <= 1; side += 2)
                {
                    if (d == 0 && side > 0) break;
                    Rect(isMajor ? "Line" : "SubLine", centerX + side * d * PxToUnits, WallTop * 0.5f,
                        isMajor ? 0.02f : 0.012f, WallTop, isMajor ? major : minor, SortWall);
                }
            }
            for (int py = 100; py <= 600; py += 100)
                Rect("HLine", centerX, py * PxToUnits, stageW, 0.012f, minor, SortWall);

            Rect("CenterLine", centerX, WallTop * 0.5f, 0.035f, WallTop, new Color(1f, 0.55f, 0.15f, 0.9f), SortWall + 1);

            var markColor = new Color(0.95f, 0.95f, 0.95f);
            Rect("Floor", centerX, -0.6f, stageW + 0.4f, 1.2f, Color.black, SortFloor);
            for (int d = 0; d <= halfPx; d += MarkStep / 2)
            {
                bool isMajor = d % MarkStep == 0;
                for (int side = -1; side <= 1; side += 2)
                {
                    if (d == 0 && side > 0) break;
                    float x = centerX + side * d * PxToUnits;
                    Rect("Tick", x, isMajor ? -0.08f : -0.05f, 0.015f, isMajor ? 0.16f : 0.1f, markColor, SortFloor + 1);
                    if (isMajor)
                    {
                        var label = NewLabel("Mark" + (side * d), d.ToString(), 1.4f, markColor);
                        label.transform.localPosition = new Vector3(x, -0.24f, 0f);
                    }
                }
            }

            Rect("LeftWall", -0.06f, 1.7f, 0.12f, 5.8f, new Color(0.1f, 0.1f, 0.12f), SortFloor + 2);
            Rect("RightWall", stageW + 0.06f, 1.7f, 0.12f, 5.8f, new Color(0.1f, 0.1f, 0.12f), SortFloor + 2);

            distanceLabel = NewLabel("Distance", "", 1.7f, new Color(1f, 0.85f, 0.2f));

        }

        void UpdateStage(GameState state)
        {
            var a = state.Fighters[0];
            var b = state.Fighters[1];
            int px = Mathf.Abs(b.X - a.X) / SimConstants.SubPixelsPerPixel; ;
            if (px != shownDistance)
            {
                shownDistance = px;
                distanceLabel.text = px + " PX";
            }
            distanceLabel.transform.localPosition = new Vector3((a.X + b.X) * 0.5f * SubToUnits, -0.43f, 0f);
        }

        void Rect(string name, float x, float y, float w, float h, Color color, int order)
        {
            var r = NewRenderer(name, white, order);
            r.color = color;
            r.transform.localPosition = new Vector3(x, y, 0f);
            r.transform.localScale = new Vector3(w, h, 1f);
        }

        TextMeshPro NewLabel(string name, string text, float size, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root, false);
            var t = go.AddComponent<TextMeshPro>();
            t.text = text;
            t.fontSize = size;
            UiKit.ApplyFont(t);
            t.alignment = TextAlignmentOptions.Center;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.color = color;
            t.sortingOrder = SortFloor + 3;
            t.rectTransform.sizeDelta = new Vector2(1.5f, 0.3f);
            return t;
        }

        public static void RenderUpper(Sprite sprite, SpriteRenderer r, Vector3 position, float facing)
        {
            r.enabled = sprite != null;
            if (sprite == null) return;
            r.sprite = sprite;
            r.color = Color.white;
            r.transform.localPosition = position;
            r.transform.localScale = new Vector3(facing, 1f, 1f);
        }

        static Color ProjectileColor(int player) => player == 0 ? new Color(0.45f, 0.8f, 1f) : new Color(1f, 0.6f, 0.2f);

        void RenderProjectile(GameState state, int i)
        {
            var p = state.Projectiles[i];
            var r = projectiles[i];
            if (!p.Active) { r.enabled = false; return; }

            var pm = Characters.Get(state.Fighters[i].CharacterId).GetMove(p.MoveId);
            var fx = DfiSprites.Effect(pm != null && pm.MeterCost > 0 ? "super" : "fireball");
            if (fx.Length > 0)
            {
                r.enabled = true;
                r.sprite = fx[(p.Age / 4) % fx.Length];
                r.color = Color.white;
                r.transform.localPosition = new Vector3(p.X * SubToUnits, p.Y * SubToUnits, 0f);
                r.transform.localScale = new Vector3(p.Facing, 1f, 1f);
                r.transform.localRotation = Quaternion.identity;
                return;
            }
            r.sprite = white;
            r.color = ProjectileColor(i);

            Box hit = Box.Empty;
            for (int b = 0; b < boxes.Count; b++)
                if (boxes[b].Type == BoxType.Projectile && boxes[b].Owner == i) { hit = boxes[b].Box; break; }
            float w = hit.IsEmpty ? 0.3f : hit.Width * SubToUnits;
            float h = hit.IsEmpty ? 0.3f : hit.Height * SubToUnits;
            float pulse = 1f + 0.12f * Mathf.Sin(p.Age * 0.9f);
            r.enabled = true;
            r.transform.localPosition = new Vector3(p.X * SubToUnits, p.Y * SubToUnits, 0f);
            r.transform.localScale = new Vector3(w * pulse, h * pulse, 1f);
            r.transform.localRotation = Quaternion.Euler(0, 0, p.Age * 12f);
        }

        void DetectEffects(GameState state)
        {
            bool continous = lastFrame >= 0 && state.Frame >= lastFrame && state.Frame - lastFrame <= MaxContinuousFrames;
            if (!continous) ResetSerials(state);
            for (int i = 0; i < 2; i++)
            {
                var f = state.Fighters[i];
                if (hitSerial[i].Fire(f.HitSerial, state.Frame))
                {
                    bool heavy = f.LastHitStrength == HitStrength.Heavy || f.LastHitStrength == HitStrength.Special;
                    if (f.LastHitBlocked)
                        SpawnSpark(f.LastHitX * SubToUnits, f.LastHitY * SubToUnits, heavy ? 0.42f : 0.26f, new Color(0.5f, 0.9f, 1f));
                    else
                    {
                        int dir = f.X > f.LastHitX ? 1 : f.X < f.LastHitX ? -1 : state.Fighters[1 - i].Facing;
                        SpawnHitFx(f.LastHitX * SubToUnits, f.LastHitY * SubToUnits, f.ComboCount, dir);
                        shake = Mathf.Max(shake, heavy || f.IsKO ? 0.015f : 0.006f);
                    }
                }
                if (parrySerial[i].Fire(f.ParrySerial, state.Frame))
                {
                    SpawnSpark(f.LastParryX * SubToUnits, f.LastParryY * SubToUnits, 0.7f, new Color(0.45f, 0.8f, 1f));
                    parryLabels[i].enabled = true;
                    parryLabelTime[i] = 0f;
                }
                if (parryLabels[i].enabled)
                {
                    parryLabelTime[i] += dt;
                    parryLabels[i].transform.localPosition = new Vector3(f.X * SubToUnits, 2.6f + parryLabelTime[i] * 0.6f, 0f);
                    var col = parryLabels[i].color;
                    col.a = 1f - parryLabelTime[i] / 0.8f;
                    parryLabels[i].color = col;
                    if (parryLabelTime[i] > 0.8f) parryLabels[i].enabled = false;
                }
            }
            if (clashSerial.Fire(state.ClashSerial, state.Frame))
                SpawnSpark(state.ClashX * SubToUnits, state.ClashY * SubToUnits, 0.5f, Color.white);
            lastFrame = state.Frame;
        }

        void ResetSerials(GameState state)
        {
            for (int i = 0; i < 2; i++)
            {
                hitSerial[i].Reset(state.Fighters[i].HitSerial);
                parrySerial[i].Reset(state.Fighters[i].ParrySerial);
            }
            clashSerial.Reset(state.ClashSerial);
        }

        public void ClearEffects()
        {
            lastFrame = -1;
            shake = 0f;
            for (int i = 0; i < sparks.Length; i++) sparks[i].Renderer.enabled = false;
            for (int i = 0; i < hitFx.Length; i++) hitFx[i].Renderer.enabled = false;
            for (int i = 0; i < 2; i++) parryLabels[i].enabled = false;
        }

        static bool AttackerInFront(GameState s, int i)
        {
            var me = s.Fighters[i];
            var opp = s.Fighters[1 - i];
            if (me.Action == FighterAction.Attack && opp.Action != FighterAction.Attack) return true;
            if (opp.Action == FighterAction.Attack) return false;
            return i == 0;
        }

        void SpawnSpark(float x, float y, float size, Color color)
        {
            ref Spark s = ref sparks[nextSpark];
            nextSpark = (nextSpark + 1) % sparks.Length;
            s.Life = 0f;
            s.Size = size;
            s.Color = color;
            s.Renderer.enabled = true;
            s.Renderer.transform.localPosition = new Vector3(x, y, 0f);
        }

        const float HitFxScale = 0.7f;

        void SpawnHitFx(float x, float y, int comboCount, float facing)
        {
            int set = Mathf.Clamp(comboCount, 1, 4);
            var frames = DfiSprites.Effect("hit" + set);
            if (frames.Length == 0)
            {
                SpawnSpark(x, y, 0.3f, new Color(1f, 0.9f, 0.3f));
                return;
            }
            ref HitFx h = ref hitFx[nextHitFx];
            nextHitFx = (nextHitFx + 1) % hitFx.Length;
            h.Frames = frames;
            h.Life = 0f;
            h.Renderer.enabled = true;
            h.Renderer.sprite = frames[0];
            h.Renderer.color = Color.white;
            h.Renderer.transform.localPosition = new Vector3(x + Random.Range(-15, 16) * PxToUnits, y + Random.Range(-15, 16) * PxToUnits, 0f);
            h.Renderer.transform.localScale = new Vector3(HitFxScale * facing, HitFxScale, 1f);
        }

        void UpdateHitFx()
        {
            const float FrameSeconds = 2f / SimConstants.FramesPerSecond;
            for (int i = 0; i < hitFx.Length; i++)
            {
                ref HitFx h = ref hitFx[i];
                if (!h.Renderer.enabled) continue;
                h.Life += dt;
                int image = (int)(h.Life / FrameSeconds);
                if (image >= h.Frames.Length) { h.Renderer.enabled = false; continue; }
                h.Renderer.sprite = h.Frames[image];
            }
        }

        void UpdateSparks()
        {
            UpdateHitFx();
            const float Duration = 0.22f;
            for (int i = 0; i < sparks.Length; i++)
            {
                ref Spark s = ref sparks[i];
                if (!s.Renderer.enabled) continue;
                s.Life += dt;
                float t = s.Life / Duration;
                if (t >= 1f) { s.Renderer.enabled = false; continue; }
                float scale = s.Size * (0.6f + t * 0.9f);
                s.Renderer.transform.localScale = new Vector3(scale, scale, 1f);
                s.Renderer.transform.localRotation = Quaternion.Euler(0, 0, 45f + t * 90f);
                var c = s.Color;
                c.a = 1f - t;
                s.Renderer.color = c;
            }
        }

        void RenderDebugBoxes(GameState state)
        {
            int used = 0;
            if (ShowHitboxes)
            {
                for (int i = 0; i < 2; i++)
                {
                    boxes.Clear();
                    FightGame.CollectBoxes(state, i, boxes);
                    for (int b = 0; b < boxes.Count; b++)
                    {
                        if (used == debugPool.Count) debugPool.Add(NewRenderer("DebugBox", white, SortDebug));
                        var r = debugPool[used++];
                        Box box = boxes[b].Box;
                        r.enabled = true;
                        r.color = DebugColor(boxes[b].Type);
                        r.transform.localPosition = new Vector3(box.CenterX * SubToUnits, box.CenterY * SubToUnits, 0f);
                        r.transform.localScale = new Vector3(box.Width * SubToUnits, box.Height * SubToUnits, 1f);
                    }
                }
            }
            for (int i = used; i < debugPool.Count; i++) debugPool[i].enabled = false;
        }

        static Color DebugColor(BoxType type)
        {
            switch (type)
            {
                case BoxType.Push: return new Color(1f, 1f, 1f, 0.18f);
                case BoxType.Hurt: return new Color(0.2f, 1f, 0.3f, 0.35f);
                case BoxType.Hit: return new Color(1f, 0.1f, 0.1f, 0.55f);
                case BoxType.Throw: return new Color(1f, 0.2f, 1f, 0.5f);
                default: return new Color(1f, 0.6f, 0f, 0.5f);
            }
        }
        Texture2D NewTexture(int w, int h)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false);
            t.filterMode = FilterMode.Point;
            t.wrapMode = TextureWrapMode.Clamp;
            textures.Add(t);
            return t;
        }

        SpriteRenderer NewRenderer(string name, Sprite sprite, int order)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root, false);
            var r = go.AddComponent<SpriteRenderer>();
            r.sprite = sprite;
            r.sortingOrder = order;
            return r;
        }

        struct HitFx
        {
            public SpriteRenderer Renderer;
            public Sprite[] Frames;
            public float Life;
        }

        struct Spark
        {
            public SpriteRenderer Renderer;
            public float Life, Size;
            public Color Color;
        }
    }
}