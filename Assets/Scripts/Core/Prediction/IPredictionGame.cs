// IPredictionGame.cs
// Extra for a rollback session that used the profile predictor
// The situation the profile uses as context for the game's current state
// A session that does not implement it still works normally

namespace DFIR.Core.Prediction
{
    public interface IPredictionGame
    {
        // situation of the specified player. player 0 = P1 
        int SituationOf(int player);
    }
}