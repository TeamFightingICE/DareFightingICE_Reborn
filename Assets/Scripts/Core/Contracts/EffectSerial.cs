// EffectSerial.cs
// Utility for tracking the serial number of effects in a rollback netcode implementation
// After a rollback, the new real event needs to be shown, but the old event should not be shown again

using DFIR.Core.Prediction;

namespace DFIR.Core
{
    public sealed class EffectSerial
    {
        //Maximum number of prediction frames allowed by GGPO 
        const int RollbackWindow = RollbackEmulator.MaxPredictionFrames;
        int prev, max, shownFrame = int.MinValue / 2;


        // Resets the serial to the given value and clears the shown frame history
        public void Reset(int serial)
        {
            prev = serial;
            max = serial;
            shownFrame = int.MinValue / 2;
        }

        // Returns true if the serial is newer than the previous serial and has not been shown in the last RollbackWindow frames
        public bool Fire(int serial, int frame)
        {
            bool rose = serial > prev;
            bool fresh = serial > max || frame - shownFrame > RollbackWindow;
            if (serial > max) max = serial;
            prev = serial;
            if (!rose || !fresh) return false;
            shownFrame = frame;
            return true;
        }
    }
}