// LlmPrompt.cs
// FightingLLM's prompt (ai/prompt.py, CustomPromptGenerator) built from this engine's GameState.
//
// FightingLLM sends DareFightingICE's FrameData as JSON: {"opponent": {...}, "self": {...}, "frame num": N}, each
// side with "remaining frames", "hp", "action", "state", "position" {left, right, top, bottom}, "speed" {x, y},
// "energy" and "projectiles" (each {"damage", "left", "right", "bottom", "top", "speed" {x, y}}), dumped like Python's
// json.dumps(indent=4), between the line "You are the best in a 2D fighting game." and the style instruction.
// Local (fine-tuned) models get that whole prompt inside llm_local.py's training template (Training()).
//
// Mapping to DareFightingICE's conventions, so a model trained on DFI data sees familiar numbers:
//   * positions in pixels on DFI's 960 x 640 screen: x from the left edge of the camera view (this stage is wider than
//     DFI's, the camera view is DFI's width), y downwards with the floor at 640; the box is the fighter's hurtbox
//     (the pushbox while invulnerable), as DFI's hit area;
//   * speed in pixels per frame, y positive downwards (DFI);
//   * "remaining frames" = frames left in the current move or hit / block stun (DFI's remainingFrame), 0 otherwise;
//   * "action" = the DFI action name: the move's MotionName during an attack (this engine uses DFI's names), otherwise
//     the closest DFI motion (STAND, FORWARD_WALK, JUMP, STAND_RECOV, DOWN, RISE...); the parry, which DFI does not
//     have, is PARRY / CROUCH_PARRY / AIR_PARRY;
//   * "state" = STAND, CROUCH, AIR or DOWN; "hp" = health (400 at the start, like DFI); "energy" = meter (0..300);
//   * "frame num" = frames since the round started (DFI's current frame number).
// Captured into LlmFrame (plain values, no references), so the AI can keep the last frames and look 15 frames back.

using System.Collections.Generic;
using System.Text;
using DFIR.Core.Sim;

namespace DFIR.Core.AI.Llm
{
    /// <summary>One fighter as FightingLLM's prompt describes it (DFI units).</summary>
    public struct LlmFighterView
    {
        public int RemainingFrames, Hp, Energy;
        public string Action, State;
        public int Left, Right, Top, Bottom, SpeedX, SpeedY;
        public bool HasProjectile;
        public int ProjectileDamage, ProjectileLeft, ProjectileRight, ProjectileTop, ProjectileBottom;
        public int ProjectileSpeedX, ProjectileSpeedY;
    }

    /// <summary>What the prompt needs from one frame.</summary>
    public struct LlmFrame
    {
        public bool Valid;
        public int Frame, FrameNum;
        public LlmFighterView P1, P2;
        public LlmFighterView Of(int player) => player == 0 ? P1 : P2;
    }

    public static class LlmPrompt
    {
        public const string FirstLine = "You are the best in a 2D fighting game.";
        public const string DefaultStyle = "ZONING";
        /// <summary>llm_local.py's default instruction (the fine-tuned models were trained with it).</summary>
        public const string DefaultInstruction =
            "You are the best and most aggressive player in a 2D fighting video game. You will receive the game state and must choose the best action.";

        const int Px = SimConstants.SubPixelsPerPixel;
        const int DfiFloorY = 640;

        public static string Instruction(string style) =>
            "Reply with only one move. Follow " + (string.IsNullOrEmpty(style) ? DefaultStyle : style) + " fighting style. And explain why you choose it.";

        /// <summary>CustomPromptGenerator.generate_prompt: first line, blank line, JSON, "----", the style instruction.</summary>
        public static string Build(in LlmFrame f, int player, string style = DefaultStyle)
        {
            var sb = new StringBuilder(2048);
            sb.Append(FirstLine).Append("\n\n");
            sb.Append("{\n");
            Character(sb, f.Of(1 - player), "opponent", 1); sb.Append(",\n");
            Character(sb, f.Of(player), "self", 1); sb.Append(",\n");
            Key(sb, "frame num", 1).Append(N(f.FrameNum)).Append('\n');
            sb.Append('}');
            sb.Append("\n----\n").Append(Instruction(style));
            return sb.ToString();
        }

        /// <summary>llm_local.py's training template around the whole prompt (for local fine-tuned models).</summary>
        public static string Training(string prompt, string instruction = DefaultInstruction) =>
            "Instruction:" + instruction + "\nInput:" + prompt + "\nOutput:\n";

        // ---- Python json.dumps(indent=4) layout ----

        // Invariant: Append(int) uses the current culture, which writes U+2212 for minus on e.g. sv-SE (not JSON)
        static string N(int v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

        static StringBuilder Indent(StringBuilder sb, int level) => sb.Append(' ', 4 * level);
        static StringBuilder Key(StringBuilder sb, string key, int level) => Indent(sb, level).Append('"').Append(key).Append("\": ");

        static void Character(StringBuilder sb, in LlmFighterView c, string key, int level)
        {
            Key(sb, key, level).Append("{\n");
            int l = level + 1;
            Key(sb, "remaining frames", l).Append(N(c.RemainingFrames)).Append(",\n");
            Key(sb, "hp", l).Append(N(c.Hp)).Append(",\n");
            Key(sb, "action", l).Append('"').Append(c.Action).Append("\",\n");
            Key(sb, "state", l).Append('"').Append(c.State).Append("\",\n");
            Key(sb, "position", l).Append("{\n");
            Key(sb, "left", l + 1).Append(N(c.Left)).Append(",\n");
            Key(sb, "right", l + 1).Append(N(c.Right)).Append(",\n");
            Key(sb, "top", l + 1).Append(N(c.Top)).Append(",\n");
            Key(sb, "bottom", l + 1).Append(N(c.Bottom)).Append('\n');
            Indent(sb, l).Append("},\n");
            Speed(sb, c.SpeedX, c.SpeedY, l).Append(",\n");
            Key(sb, "energy", l).Append(N(c.Energy)).Append(",\n");
            if (!c.HasProjectile) Key(sb, "projectiles", l).Append("[]\n");
            else
            {
                Key(sb, "projectiles", l).Append("[\n");
                Indent(sb, l + 1).Append("{\n");
                int p = l + 2;
                Key(sb, "damage", p).Append(N(c.ProjectileDamage)).Append(",\n");
                Key(sb, "left", p).Append(N(c.ProjectileLeft)).Append(",\n");
                Key(sb, "right", p).Append(N(c.ProjectileRight)).Append(",\n");
                Key(sb, "bottom", p).Append(N(c.ProjectileBottom)).Append(",\n");
                Key(sb, "top", p).Append(N(c.ProjectileTop)).Append(",\n");
                Speed(sb, c.ProjectileSpeedX, c.ProjectileSpeedY, p).Append('\n');
                Indent(sb, l + 1).Append("}\n");
                Indent(sb, l).Append("]\n");
            }
            Indent(sb, level).Append('}');
        }

        static StringBuilder Speed(StringBuilder sb, int x, int y, int level)
        {
            Key(sb, "speed", level).Append("{\n");
            Key(sb, "x", level + 1).Append(N(x)).Append(",\n");
            Key(sb, "y", level + 1).Append(N(y)).Append('\n');
            return Indent(sb, level).Append('}');
        }

        // ---- Capture ----

        /// <summary>The prompt's view of a state. 'scratch' is reused for the hurtbox lookup.</summary>
        public static LlmFrame Capture(GameState s, List<SimBox> scratch)
        {
            int viewLeft = s.CameraX - SimConstants.CameraHalfWidth;
            return new LlmFrame
            {
                Valid = true,
                Frame = s.Frame,
                FrameNum = SimConstants.RoundFrames - s.RoundTimer,
                P1 = Fighter(s, 0, viewLeft, scratch),
                P2 = Fighter(s, 1, viewLeft, scratch),
            };
        }

        static LlmFighterView Fighter(GameState s, int index, int viewLeft, List<SimBox> scratch)
        {
            var f = s.Fighters[index];
            var def = Characters.Get(f.CharacterId);
            MoveDef m = f.Action == FighterAction.Attack && f.MoveId >= 0 ? def.GetMove(f.MoveId) : null;

            scratch.Clear();
            FightGame.CollectBoxes(s, index, scratch);
            Box body = Box.Empty, push = Box.Empty, proj = Box.Empty;
            foreach (var b in scratch)
            {
                if (b.Type == BoxType.Hurt && body.IsEmpty) body = b.Box;
                else if (b.Type == BoxType.Push) push = b.Box;
                else if (b.Type == BoxType.Projectile) proj = b.Box;
            }
            if (body.IsEmpty) body = push;

            var v = new LlmFighterView
            {
                RemainingFrames = Remaining(f, m),
                Hp = f.Health,
                Energy = f.Meter,
                Action = ActionName(f, m),
                State = StateName(f),
                Left = (body.X0 - viewLeft) / Px,
                Right = (body.X1 - viewLeft) / Px,
                Top = DfiFloorY - body.Y1 / Px,
                Bottom = DfiFloorY - body.Y0 / Px,
                SpeedX = f.VelX / Px,
                SpeedY = -f.VelY / Px,
            };
            var p = s.Projectiles[index];
            if (p.Active && !proj.IsEmpty)
            {
                v.HasProjectile = true;
                v.ProjectileDamage = def.GetMove(p.MoveId).Projectile.Damage;
                v.ProjectileLeft = (proj.X0 - viewLeft) / Px;
                v.ProjectileRight = (proj.X1 - viewLeft) / Px;
                v.ProjectileTop = DfiFloorY - proj.Y1 / Px;
                v.ProjectileBottom = DfiFloorY - proj.Y0 / Px;
                v.ProjectileSpeedX = p.VelX / Px;
                v.ProjectileSpeedY = -p.VelY / Px;
            }
            return v;
        }

        static int Remaining(Fighter f, MoveDef m)
        {
            switch (f.Action)
            {
                case FighterAction.Attack: return m != null && m.Total > f.MoveFrame ? m.Total - f.MoveFrame : 0;
                case FighterAction.Hitstun: return f.HitstunRemaining;
                case FighterAction.Blockstun: return f.BlockstunRemaining;
                default: return 0;
            }
        }

        /// <summary>The DFI action name closest to what the fighter is doing.</summary>
        public static string ActionName(Fighter f, MoveDef m)
        {
            switch (f.Action)
            {
                case FighterAction.Attack: return m != null && !string.IsNullOrEmpty(m.MotionName) ? m.MotionName : "STAND";
                case FighterAction.Idle: return f.Crouching ? "CROUCH" : "STAND";
                case FighterAction.WalkForward: return "FORWARD_WALK";
                case FighterAction.WalkBackward: return "STAND_GUARD";   // DFI has no back walk: holding back guards
                case FighterAction.Crouch: return "CROUCH";
                case FighterAction.Prejump:
                case FighterAction.Jump:
                    int dir = f.JumpDirection * f.Facing;
                    return dir > 0 ? "FOR_JUMP" : dir < 0 ? "BACK_JUMP" : "JUMP";
                case FighterAction.Landing: return "LANDING";
                case FighterAction.Hitstun: return f.Airborne ? "AIR_RECOV" : f.Crouching ? "CROUCH_RECOV" : "STAND_RECOV";
                case FighterAction.Blockstun: return f.Crouching ? "CROUCH_GUARD_RECOV" : "STAND_GUARD_RECOV";
                case FighterAction.Launched: return "CHANGE_DOWN";
                case FighterAction.Knockdown:
                case FighterAction.KO: return "DOWN";
                case FighterAction.WakeUp: return "RISE";
                case FighterAction.BeingThrown: return "THROW_SUFFER";
                case FighterAction.Parry: return f.Airborne ? "AIR_PARRY" : f.ParryLow ? "CROUCH_PARRY" : "PARRY";
                default: return "STAND";   // Win, TimeLose
            }
        }

        public static string StateName(Fighter f)
        {
            if (f.Airborne) return "AIR";
            if (f.Action == FighterAction.Knockdown || f.Action == FighterAction.KO || f.Action == FighterAction.WakeUp) return "DOWN";
            return f.Crouching ? "CROUCH" : "STAND";
        }
    }
}
