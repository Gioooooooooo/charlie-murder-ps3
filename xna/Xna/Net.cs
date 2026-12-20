// Microsoft.Xna.Framework.Net: players, packets and session descriptions. The session itself is in
// NetworkSession.cs, the wire protocol in NetTransport.cs, the sockets in xna/native/xna_net.c.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Microsoft.Xna.Framework.GamerServices;

namespace Microsoft.Xna.Framework.Net
{
    public enum NetworkSessionState { Lobby = 0, Playing = 1, Ended = 2 }      // games compare with these numbers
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
        internal readonly byte Id;
        internal int Failures;      // messages that made the game throw
        internal NetworkMachine(byte id) { Id = id; }
        public void RemoveFromSession() { }
        // games tell machines apart by hash code, so two must never be equal by chance
        public override int GetHashCode() { return 1000 + Id; }
    }

    public class NetworkGamer : Gamer
    {
        private readonly byte id;
        private readonly NetworkMachine machine;
        internal byte Player;         // PlayerIndex on its own machine
        internal bool Announced;      // GamerJoined has been raised
        internal bool Gone;
        internal long HeardSince, HeardLast;      // the current run of game data without a long gap
        internal NetworkGamer(string tag, byte id, NetworkMachine machine) : base(tag) { this.id = id; this.machine = machine; }
        public byte Id { get { return id; } }
        public bool IsGuest { get { return false; } }
        public bool IsHost { get { return machine.Id == NetworkSession.HostMachine; } }
        public bool IsLocal { get { return this is LocalNetworkGamer; } }
        public bool IsTalking { get { return false; } }
        public bool IsReady { get; set; }
        public NetworkMachine Machine { get { return machine; } }
    }

    public sealed class LocalNetworkGamer : NetworkGamer
    {
        private readonly SignedInGamer signedInGamer;
        private readonly NetworkSession session;
        private readonly Queue<byte[]> data = new Queue<byte[]>();
        private readonly Queue<NetworkGamer> senders = new Queue<NetworkGamer>();

        internal LocalNetworkGamer(NetworkSession session, SignedInGamer g, string tag, byte id, NetworkMachine machine) : base(tag, id, machine)
        {
            this.session = session;
            signedInGamer = g;
        }
        public SignedInGamer SignedInGamer { get { return signedInGamer; } }

        internal bool HasData { get { return senders.Count > 0; } }
        internal void Deliver(byte[] payload, NetworkGamer sender)
        {
            long now = Native.Ticks();
            if (now - sender.HeardLast > NetworkSession.LongGap) sender.HeardSince = now;
            sender.HeardLast = now;
            data.Enqueue(payload);
            senders.Enqueue(sender);
        }

        public bool IsDataAvailable
        {
            get
            {
                session.Reading = null;      // done with the last message
                while (senders.Count > 0 && senders.Peek().Gone) { senders.Dequeue(); data.Dequeue(); }
                return senders.Count > 0 && senders.Peek().Announced;
            }
        }
        public int ReceiveData(PacketReader reader, out NetworkGamer sender)
        {
            if (!IsDataAvailable) { sender = null; return 0; }
            byte[] payload = data.Dequeue();
            sender = senders.Dequeue();
            reader.Load(payload);
            session.Reading = sender;
            return payload.Length;
        }
        public void SendData(PacketWriter writer, SendDataOptions options, NetworkGamer recipient)
        {
            if (recipient == null) throw new ArgumentNullException("recipient");
            byte[] payload = writer.ToArray();
            writer.Reset();
            session.SendGameData(this, recipient, payload, options);
        }
        public void SendData(PacketWriter writer, SendDataOptions options)
        {
            byte[] payload = writer.ToArray();
            writer.Reset();
            for (int i = 0; i < session.AllGamers.Count; i++) session.SendGameData(this, session.AllGamers[i], payload, options);
        }
        public void SendPartyInvites() { }
    }

    public class PacketReader : BinaryReader
    {
        private readonly MemoryStream ms;
        public PacketReader() : this(new MemoryStream()) { }
        PacketReader(MemoryStream ms) : base(ms) { this.ms = ms; }
        public int Length { get { return (int)ms.Length; } }
        public int Position { get { return (int)ms.Position; } set { ms.Position = value; } }
        /// <summary>At most what is there: a string's length may be any number in a damaged packet.</summary>
        public override byte[] ReadBytes(int count) { return base.ReadBytes(Math.Min(count, Math.Max(0, Length - Position))); }
        internal void Load(byte[] data) { Load(data, data.Length); }
        internal void Load(byte[] data, int length)
        {
            ms.SetLength(0);
            ms.Position = 0;
            ms.Write(data, 0, length);
            ms.Position = 0;
        }
    }

    public class PacketWriter : BinaryWriter
    {
        private MemoryStream ms;
        public PacketWriter() : this(new MemoryStream()) { }
        PacketWriter(MemoryStream ms) : base(ms) { this.ms = ms; }
        public int Length { get { return (int)ms.Length; } }
        public int Position { get { return (int)ms.Position; } set { ms.Position = value; } }
        internal void Reset() { ms.SetLength(0); ms.Position = 0; }
        internal byte[] ToArray() { return ms.ToArray(); }
    }

    public sealed class QualityOfService
    {
        private readonly TimeSpan roundtrip;
        internal QualityOfService(TimeSpan roundtrip) { this.roundtrip = roundtrip; }
        public TimeSpan AverageRoundtripTime { get { return roundtrip; } }
        public bool IsAvailable { get { return true; } }
    }

    public sealed class AvailableNetworkSession
    {
        internal uint Ip;
        internal int Port;
        internal uint SessionId;
        internal QualityOfService Quality;
        internal byte[] SessionKey, Room;          // Room: the room key, or the session's invite secret
        internal NetworkSessionProperties Properties;
        internal List<SignedInGamer> Joining;      // who searched; they are the ones who join
        internal string Relay;                     // from CellLink: the way to the host through its relay, or null
        internal bool FromCellLink;                // found on CellLink's server, not on the network; Room is its invite secret
        internal AvailableNetworkSession() { }
        public QualityOfService QualityOfService { get { return Quality; } }
        // Not known before joining: the answer to a search is not encrypted, so it names nobody.
        public string HostGamertag { get { return ""; } }
        public int CurrentGamerCount { get { return 1; } }
        public NetworkSessionProperties SessionProperties { get { return Properties; } }
    }

    public sealed class AvailableNetworkSessionCollection : ReadOnlyCollection<AvailableNetworkSession>, IDisposable
    {
        internal AvailableNetworkSessionCollection(List<AvailableNetworkSession> l) : base(l) { }
        /// <summary>The invite secrets from CellLink are wiped. A join that has begun has its own copy.</summary>
        public void Dispose()
        {
            for (int i = 0; i < Count; i++)
                if (this[i].FromCellLink) { NetCrypto.Wipe(this[i].Room); this[i].Relay = null; }
        }
    }

    public class NetworkSessionProperties
    {
        private const int Size = 8;
        private readonly bool[] set = new bool[Size];
        private readonly int[] values = new int[Size];
        public NetworkSessionProperties() { }
        public int? this[int index]
        {
            get { if (set[index]) return values[index]; return null; }
            set { set[index] = value.HasValue; values[index] = value.HasValue ? value.Value : 0; }
        }

        internal void Write(PacketWriter w)
        {
            int mask = 0;
            for (int i = 0; i < Size; i++) if (set[i]) mask |= 1 << i;
            w.Write((byte)mask);
            for (int i = 0; i < Size; i++) if (set[i]) w.Write(values[i]);
        }
        internal static NetworkSessionProperties Read(PacketReader r)
        {
            NetworkSessionProperties p = new NetworkSessionProperties();
            int mask = r.ReadByte();
            for (int i = 0; i < Size; i++) if ((mask & (1 << i)) != 0) { p.set[i] = true; p.values[i] = r.ReadInt32(); }
            return p;
        }
        /// <summary>Every property the search sets must be equal in the session.</summary>
        internal bool Matches(NetworkSessionProperties search)
        {
            for (int i = 0; i < Size; i++) if (search.set[i] && (!set[i] || values[i] != search.values[i])) return false;
            return true;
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
}
