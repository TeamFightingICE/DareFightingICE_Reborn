// RollbackGame.cs
// Interface for a deterministic implementation of a fighting game that supports rollback netcode
// Same starting state and same inputs
// bit identical state and Checksum() on each machine

namespace DFIR.Core
{
    public interface IRollbackGame
    {
        // Frame number of the current state, 0 before the first Step call 
        int Frame { get; }
        // True if the game has completed all rounds and the result is shown
        bool IsFinished { get; }
        // Advance the game by one frame (1/60 s) using both player's inputs
        void Step(ushort inputP1, ushort inputP2);
        // Save the current state of the game to a byte array for rollback and replay
        byte[] SaveState();
        // Load a previously saved state of the game from a byte array for rollback and replay
        void LoadState(byte[] state);
        // Returns a checksum of the current state for verification across machines
        uint Checksum();
    }
}