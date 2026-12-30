// DfiSprites.cs

using System.Collections.Generic;
using DFIR.Core.Sim;
using UnityEngine;


namespace DFIR.Game
{
    public static class DfiSprites
    {
        const float CharacterPixelsPerUnit = 50f;
        const float EffectPixelsPerUnit = 100f;

        static readonly Dictionary<(int character, string folder), Sprite[]> cache = new Dictionary<(int, string), Sprite[]>();
        static readonly Sprite[] None = new Sprite[0];
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => cache.Clear();

        public static Sprite[] Folder(CharacterDef def, string folder)
        {
            var key = (def.Id, folder);
            if (cache.TryGetValue(key, out var sprites)) return sprites;

            var textures = Resources.LoadAll<Texture2D>("Characters/" + def.Name + "/" + folder);
            if (textures == null || textures.Length == 0)
            {
                cache[key] = None;
                return None;
            }
            System.Array.Sort(textures, (a, b) => string.CompareOrdinal(a.name, b.name));
            sprites = new Sprite[textures.Length];
            for (int i = 0; i < textures.Length; i++)
            {
                var t = textures[i];
                float px = def.BodyCenterX * 0.5f / t.width;
                float py = (def.GraphicHeight - def.FeetY) * 0.5f / t.height;
                sprites[i] = Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(px, py), CharacterPixelsPerUnit, 0, SpriteMeshType.FullRect);
            }
            cache[key] = sprites;
            return sprites;
        }

        public static bool HasSprites(CharacterDef def)
        {
            var anim = def.Animation("STAND");
            return anim != null && Folder(def, anim.Folder).Length > 0;
        }

        public static Sprite Frame(CharacterDef def, string motion, int elapsed, bool clampToEnd = false)
        {
            var anim = def.Animation(motion);
            if (anim == null) return null;
            var frames = Folder(def, anim.Folder);
            if (frames.Length == 0) return null;
            int n = anim.Frames > 0 ? anim.Frames : frames.Length;
            if (elapsed < 0) elapsed = 0;
            int i = clampToEnd ? (elapsed >= n ? n - 1 : elapsed) : elapsed % n;
            if (clampToEnd && i >= frames.Length) i = frames.Length - 1;
            return i < frames.Length ? frames[i] : frames[0];
        }

        public const string UpperMotion = "STAND_F_D_DFB";
        const int UpperFramesPerImage = 3;
        const int UpperForwardShift = 30 * SimConstants.SubPixelsPerPixel;

        public static Sprite Upper(Fighter f, out Vector3 position, out float facing)
        {
            position = Vector3.zero;
            facing = f.Facing;
            if (f.Action != FighterAction.Attack) return null;
            var c = Characters.Get(f.CharacterId);
            var m = c.GetMove(f.MoveId);
            if (m == null || m.MotionName != UpperMotion || m.Hitbox.IsEmpty) return null;
            int t = f.MoveFrame - m.FirstActiveFrame;
            var frames = Effect("upper_" + c.Name);
            if (t < 0 || frames.Length == 0 || t >= frames.Length * UpperFramesPerImage) return null;
            var anim = c.Animation(m.MotionName);
            int ex, ey;
            if (anim != null && (anim.EffectX != 0 || anim.EffectY != 0)) { ex = anim.EffectX + UpperForwardShift; ey = anim.EffectY; }
            else
            {
                var hit = m.Hitbox;
                ex = hit.CenterX; ey = hit.CenterY;
            }
            position = new Vector3((f.X + f.Facing * ex) / 10000f, (f.Y + ey) / 10000f, 0f);
            return frames[t / UpperFramesPerImage];
        }

        public static Sprite[] Effect(string name)
        {
            var key = (-1, name);
            if (cache.TryGetValue(key, out var sprites)) return sprites;
            var textures = Resources.LoadAll<Texture2D>("Effects/" + name);
            if (textures == null || textures.Length == 0)
            {
                cache[key] = None;
                return None;
            }
            System.Array.Sort(textures, (a, b) => string.CompareOrdinal(a.name, b.name));
            sprites = new Sprite[textures.Length];
            for (int i = 0; i < textures.Length; i++)
            {
                var t = textures[i];
                sprites[i] = Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(0.5f, 0.5f), EffectPixelsPerUnit, 0, SpriteMeshType.FullRect);
            }
            cache[key] = sprites;
            return sprites;
        }

        public static int AnimTime(MoveDef m, MotionAnimation anim, int elapsed)
        {
            if (anim == null || anim.Frames <= 0 || anim.Startup <= 0 || m.Total <= 0) return elapsed;
            int n = anim.Frames;
            int aSu = anim.Startup < n ? anim.Startup : n - 1;
            int aAct = m.Projectile != null ? 1 : anim.Active < 1 ? 1 : anim.Active;
            if (aSu + aAct > n) aAct = n - aSu;
            int su = m.Startup, act = m.Active < 1 ? 1 : m.Active, rec = m.Recovery;
            if (elapsed < su) return elapsed * aSu / su;
            elapsed -= su;
            if (elapsed < act) return aSu + elapsed * aAct / act;
            elapsed -= act;
            int aRec = n - aSu - aAct;
            if (rec <= 0 || aRec <= 0) return aSu + aAct + elapsed;
            return aSu + aAct + (elapsed < rec ? elapsed * aRec / rec : aRec);
        }

        public static string MotionFor(Fighter f, CharacterDef def, out int elapsed, out bool clampToEnd)
        {
            elapsed = f.ActionFrame > 0 ? f.ActionFrame - 1 : 0;
            clampToEnd = false;
            switch (f.Action)
            {
                case FighterAction.Attack:
                    {
                        var m = def.GetMove(f.MoveId);
                        elapsed = f.MoveFrame > 0 ? f.MoveFrame - 1 : 0;
                        clampToEnd = true;
                        if (m == null) return "STAND";
                        if (m.Type == MoveType.Throw && f.MoveConnected && def.Animation("THROW_HIT") != null)
                        {
                            elapsed = f.MoveFrame > m.FirstActiveFrame ? f.MoveFrame - m.FirstActiveFrame : 0;
                            return "THROW_HIT";
                        }
                        elapsed = AnimTime(m, def.Animation(m.MotionName), elapsed);
                        return m.MotionName;
                    }
                case FighterAction.WalkForward: return "FORWARD_WALK";
                // No separate backward walk animation, using forward walk flipped instead
                case FighterAction.WalkBackward: return "FORWARD_WALK";
                case FighterAction.Crouch: return "CROUCH";
                case FighterAction.Prejump:
                    return f.JumpDirection == 0 ? "JUMP" : f.JumpDirection == f.Facing ? "FOR_JUMP" : "BACK_JUMP";
                case FighterAction.Jump: return "AIR";
                case FighterAction.Landing: return "LANDING";
                case FighterAction.Hitstun:
                    clampToEnd = true;
                    return f.Crouching ? "CROUCH_RECOV" : "STAND_RECOV";
                case FighterAction.Blockstun:
                    return f.Crouching ? "CROUCH_GUARD" : "STAND_GUARD";
                case FighterAction.Parry:
                    clampToEnd = true;
                    return f.Airborne ? "AIR_GUARD" : f.ParryLow ? "CROUCH_GUARD" : "STAND_GUARD";
                case FighterAction.Launched:
                    clampToEnd = true;
                    return "AIR_RECOV";
                case FighterAction.Knockdown:
                case FighterAction.KO:
                    clampToEnd = true;
                    return "DOWN";
                case FighterAction.WakeUp:
                    clampToEnd = true;
                    return "RISE";
                case FighterAction.BeingThrown:
                    clampToEnd = true;
                    return "THROW_SUFFER";
                default:
                    return "STAND";
            }
        }
    }
}