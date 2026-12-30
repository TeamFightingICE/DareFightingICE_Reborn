// InputPredictors.cs
// Swappable rollback input prediction: the guess a peer uses for the remote player's input on frames it has
// not received yet. Offline they are measured with RollbackEmulator (Tools/RollbackLab); in a real session the
// DFIR GGPO fork calls them (GgpoSessionBase.SetInputPredictor, docs/GGPO_FORK.md). Without a predictor GGPO
// uses its own rule, which is STANDARD.
//
//   STANDARD            GGPO's rule: the remote player keeps doing what they did on the last received frame.
//   PLAYER              this player's InputProfile (how they played in earlier matches).
//   PLAYER_CHARACTER    the player's profile, blended with a CHARACTER profile (how everyone plays this character),
//                       which takes over where the player's own data is thin.
//   CHARACTER           the character profile alone (diagnostic: separates "personal" from "general" gains).
//
// Each guess is a rollout from the last received frame: step the profile one frame at a time, taking the most
// likely next input, until the requested frame. With no data for a context it falls back to repeating the
// current input, i.e. to STANDARD.


using System;

namespace DFIR.Core.Prediction
{
    public enum PredictorType
    {
        Standard,
        Player,
        PlayerCharacter,
        Character
    }

    public enum ProfileBlend
    {
        PlayerFirst,
        Fallback,
        Joint,
    }

    public interface IRemoteHistory
    {
        int LastConfirmed { get; }
        ushort Confirmed(int frame);

        // Situation.Of on this peer's timeline which was last confirmed. Valid for each frame up to the one being predicted
        int SituationBefore(int frame);
    }

    public interface IExtraHistory : IRemoteHistory
    {
        uint ExtraBefore(int frame);
    }

    public interface IInputPredictor
    {
        string Name { get; }

        void BeginMatch();

        ushort Predict(IRemoteHistory history, int frame);
    }

    public static class InputPredictors
    {
        public static string Name(PredictorType type)
        {
            switch (type)
            {
                case PredictorType.Standard: return "STANDARD";
                case PredictorType.Player: return "PLAYER";
                case PredictorType.PlayerCharacter: return "PLAYER+CHARACTER";
                case PredictorType.Character: return "CHARACTER";
                default: throw new ArgumentOutOfRangeException(nameof(type), type, null);
            }
        }

        public static bool TryParse(string s, out PredictorType type)
        {
            switch ((s ?? "").Trim().ToUpperInvariant().Replace("_", "+").Replace("-", "+"))
            {
                case "STANDARD": case "GGPO": type = PredictorType.Standard; return true;
                case "PLAYER": type = PredictorType.Player; return true;
                case "PLAYER+CHARACTER": case "PLAYER+CHAR": type = PredictorType.PlayerCharacter; return true;
                case "CHARACTER": case "CHAR": type = PredictorType.Character; return true;
                default: type = default; return false;
            }
        }

        public static IInputPredictor Create(PredictorType type, InputProfile player, InputProfile character, ProfileOptions options = null, InputProfile[] groups = null)
        {
            var o = options ?? new ProfileOptions();
            switch (type)
            {
                case PredictorType.Standard: return new StandardPredictor();
                case PredictorType.Player: return new ProfilePredictor(Name(type), player, null, null, o, o.Adapt);
                case PredictorType.PlayerCharacter: return new ProfilePredictor(Name(type), player, character, groups, o, o.Adapt);
                case PredictorType.Character: return new ProfilePredictor(Name(type), null, character, groups, o, false);
                default: throw new ArgumentOutOfRangeException(nameof(type), type, null);
            }
        }
    }

    public sealed class StandardPredictor : IInputPredictor
    {
        public string Name => "STANDARD";
        public void BeginMatch() { }

        public ushort Predict(IRemoteHistory history, int frame)
        {
            int k = history.LastConfirmed;
            return k < 0 ? (ushort)0 : (ushort)InputProfile.Symbol(history.Confirmed(k));
        }
    }
}