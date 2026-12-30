// ReplayFormatException.cs
// Defines an exception type for invalid replay formats

using System;

namespace DFIR.Core.Replay
{
    public class ReplayFormatException : Exception
    {
        public ReplayFormatException(string message) : base(message) { }
        public ReplayFormatException(string message, Exception inner) : base(message, inner) { }
    }
}