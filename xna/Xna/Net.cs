// Microsoft.Xna.Framework.Net: no network. Creating, finding or joining a session fails with
// NetworkNotAvailableException, as XNA does when no LIVE or system link connection exists;
// the asynchronous forms complete at once and fail in their End* call.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Microsoft.Xna.Framework.GamerServices;

namespace Microsoft.Xna.Framework.Net
{
    public enum NetworkSessionState { Creating = 0, Lobby = 1, Playing = 2, Ended = 3 }
    public enum NetworkSessionType { Local = 0, SystemLink = 1, PlayerMatch = 2, Ranked = 3 }
    [Flags] public enum SendDataOptions { None = 0, Reliable = 1, InOrder = 2, ReliableInOrder = 3, Chat = 4 }
    public enum NetworkSessionEndReason { ClientSignedOut = 0, HostEndedSession = 1, RemovedByHost = 2, Disconnected = 3 }

    public class NetworkException : Exception
    {
        public NetworkException() : base("Network error.") { }
        public NetworkException(string message) : base(message) { }
    }
    public class NetworkNotAvailableException : NetworkException
    {
        public NetworkNotAvailableException() : base("No network connection is available.") { }
    }

    public sealed class NetworkMachine
    {
        public void RemoveFromSession() { }
    }

    public class NetworkGamer : Gamer
    {
        private readonly byte id;
        internal NetworkGamer(string tag, byte id) : base(tag) { this.id = id; }
        public byte Id { get { return id; } }
        public bool IsGuest { get { return false; } }
        public bool IsHost { get { return true; } }
        public bool IsLocal { get { return true; } }
        public bool IsTalking { get { return false; } }
        public bool IsReady { get; set; }
        public NetworkMachine Machine { get { return new NetworkMachine(); } }
    }

    public sealed class LocalNetworkGamer : NetworkGamer
    {
        private readonly SignedInGamer signedInGamer;
        internal LocalNetworkGamer(SignedInGamer g, byte id) : base(g.Gamertag, id) { signedInGamer = g; }
        public SignedInGamer SignedInGamer { get { return signedInGamer; } }
        public bool IsDataAvailable { get { return false; } }
        public int ReceiveData(PacketReader data, out NetworkGamer sender) { sender = null; return 0; }
        public void SendData(PacketWriter data, SendDataOptions options, NetworkGamer recipient) { data.Reset(); }
        public void SendData(PacketWriter data, SendDataOptions options) { data.Reset(); }
        public void SendPartyInvites() { }
    }

    public class PacketReader : BinaryReader
    {
        private readonly MemoryStream ms;
        public PacketReader() : this(new MemoryStream()) { }
        PacketReader(MemoryStream ms) : base(ms) { this.ms = ms; }
        public int Length { get { return (int)ms.Length; } }
        public int Position { get { return (int)ms.Position; } set { ms.Position = value; } }
    }

    public class PacketWriter : BinaryWriter
    {
        private MemoryStream ms;
        public PacketWriter() : this(new MemoryStream()) { }
        PacketWriter(MemoryStream ms) : base(ms) { this.ms = ms; }
        public int Length { get { return (int)ms.Length; } }
        public int Position { get { return (int)ms.Position; } set { ms.Position = value; } }
        internal void Reset() { ms.SetLength(0); ms.Position = 0; }
    }

    public sealed class QualityOfService
    {
        public TimeSpan AverageRoundtripTime { get { return TimeSpan.Zero; } }
        public bool IsAvailable { get { return false; } }
    }

    public sealed class AvailableNetworkSession
    {
        public QualityOfService QualityOfService { get { return new QualityOfService(); } }
    }

    public sealed class AvailableNetworkSessionCollection : ReadOnlyCollection<AvailableNetworkSession>, IDisposable
    {
        internal AvailableNetworkSessionCollection() : base(new List<AvailableNetworkSession>()) { }
        public void Dispose() { }
    }

    public class NetworkSessionProperties
    {
        private readonly Dictionary<int, int?> values = new Dictionary<int, int?>();
        public NetworkSessionProperties() { }
        public int? this[int index]
        {
            get { int? v; return values.TryGetValue(index, out v) ? v : null; }
            set { values[index] = value; }
        }
    }

    public class GameStartedEventArgs : EventArgs { }
    public class GameEndedEventArgs : EventArgs { }
    public class GamerJoinedEventArgs : EventArgs
    {
        private readonly NetworkGamer gamer;
        public GamerJoinedEventArgs(NetworkGamer gamer) { this.gamer = gamer; }
        public NetworkGamer Gamer { get { return gamer; } }
    }
    public class GamerLeftEventArgs : EventArgs
    {
        private readonly NetworkGamer gamer;
        public GamerLeftEventArgs(NetworkGamer gamer) { this.gamer = gamer; }
        public NetworkGamer Gamer { get { return gamer; } }
    }
    public class NetworkSessionEndedEventArgs : EventArgs
    {
        private readonly NetworkSessionEndReason reason;
        public NetworkSessionEndedEventArgs(NetworkSessionEndReason endReason) { reason = endReason; }
        public NetworkSessionEndReason EndReason { get { return reason; } }
    }

    public sealed class NetworkSession : IDisposable
    {
        private bool disposed;
        private readonly GamerCollection<NetworkGamer> allGamers = new GamerCollection<NetworkGamer>(new List<NetworkGamer>());
        private readonly GamerCollection<NetworkGamer> remoteGamers = new GamerCollection<NetworkGamer>(new List<NetworkGamer>());
        private readonly GamerCollection<LocalNetworkGamer> localGamers = new GamerCollection<LocalNetworkGamer>(new List<LocalNetworkGamer>());
        private NetworkSession() { }

        public static event EventHandler<InviteAcceptedEventArgs> InviteAccepted;
        public event EventHandler<GameStartedEventArgs> GameStarted;
        public event EventHandler<GameEndedEventArgs> GameEnded;
        public event EventHandler<GamerJoinedEventArgs> GamerJoined;
        public event EventHandler<GamerLeftEventArgs> GamerLeft;
        public event EventHandler<NetworkSessionEndedEventArgs> SessionEnded;

        static Exception Offline() { return new NetworkNotAvailableException(); }

        public static NetworkSession Create(NetworkSessionType sessionType, int maxLocalGamers, int maxGamers) { throw Offline(); }
        public static NetworkSession JoinInvited(int maxLocalGamers) { throw Offline(); }
        public static IAsyncResult BeginCreate(NetworkSessionType sessionType, IEnumerable<SignedInGamer> localGamers, int maxGamers, int privateGamerSlots, NetworkSessionProperties sessionProperties, AsyncCallback callback, object asyncState)
        { return CompletedAsyncResult.Run(callback, asyncState, null); }
        public static IAsyncResult BeginFind(NetworkSessionType sessionType, IEnumerable<SignedInGamer> localGamers, NetworkSessionProperties searchProperties, AsyncCallback callback, object asyncState)
        { return CompletedAsyncResult.Run(callback, asyncState, null); }
        public static IAsyncResult BeginJoin(AvailableNetworkSession availableSession, AsyncCallback callback, object asyncState)
        { return CompletedAsyncResult.Run(callback, asyncState, null); }
        public static IAsyncResult BeginJoinInvited(IEnumerable<SignedInGamer> localGamers, AsyncCallback callback, object asyncState)
        { return CompletedAsyncResult.Run(callback, asyncState, null); }
        public static NetworkSession EndCreate(IAsyncResult result) { throw Offline(); }
        public static AvailableNetworkSessionCollection EndFind(IAsyncResult result) { throw Offline(); }
        public static NetworkSession EndJoin(IAsyncResult result) { throw Offline(); }
        public static NetworkSession EndJoinInvited(IAsyncResult result) { throw Offline(); }

        public void AddLocalGamer(SignedInGamer gamer) { }
        public void StartGame() { }
        public void EndGame() { }
        public void Update() { }
        public void Dispose() { disposed = true; }

        public GamerCollection<NetworkGamer> AllGamers { get { return allGamers; } }
        public GamerCollection<NetworkGamer> RemoteGamers { get { return remoteGamers; } }
        public GamerCollection<LocalNetworkGamer> LocalGamers { get { return localGamers; } }
        public bool IsDisposed { get { return disposed; } }
        public bool IsHost { get { return true; } }
        public bool AllowJoinInProgress { get; set; }
        public int MaxGamers { get { return 4; } }
        public int PrivateGamerSlots { get; set; }
        public NetworkSessionState SessionState { get { return NetworkSessionState.Lobby; } }
        public TimeSpan SimulatedLatency { get; set; }
        public float SimulatedPacketLoss { get; set; }
    }
}
