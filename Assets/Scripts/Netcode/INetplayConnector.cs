// INetplayConnector.cs 

using System; 

namespace DFIR.Netcode
{
    public enum ConnectState {Waiting, Ready, Failed}

    public interface INetplayConnector : IDisposable
    {
        ConnectState State { get; }
        string Error { get; }
        void Poll();
        int LocalPlayer { get; }
        int LocalPort { get; }
        string RemoteHost { get; }
        int RemotePort { get; }
        int P1Character { get; }
        int P2Character { get; }
        int Seed { get; }
        int FrameDelay { get; }

        string Description { get; } 
    }
}