// The wire protocol under NetworkSession. Every UDP packet starts with
//   "CMN2"  byte type  uint id   (id = the session, or the search for Find / Found)
// Find/Found/Join/Accept/Refuse stand alone. Join carries a random token that only the two machines
// know; every later packet between them, Data and Leave, starts with it, so packets of an earlier
// visit or from a stranger who knows the session id have no effect.
// Data belongs to a NetConnection, which numbers, acknowledges and resends the reliable messages,
// splits long ones, and delivers them in order. Unreliable messages are sent once, and one that
// arrives after a newer one is dropped. Data for a session its receiver is not in is answered with
// Leave, so nobody stays in a session that is gone.
using System;
using System.Collections.Generic;

namespace Microsoft.Xna.Framework.Net
{
    internal enum NetPacketType : byte { Find = 1, Found, Join, Accept, Refuse, Leave, Data }

    internal sealed class NetPacket
    {
        internal NetPacketType Type;
        internal uint Id;
        internal uint Ip;
        internal int Port;
        internal PacketReader Reader;      // after the header; valid until the next Receive
    }

    internal static class NetTransport
    {
        internal const long Millisecond = 10000, Second = 1000 * Millisecond;
        private const uint Magic = 0x324E4D43;      // "CMN2" as written
        private const int MaxPerPoll = 500;         // packets; more wait for the next frame
        private static readonly byte[] buffer = new byte[2048];
        private static readonly PacketReader reader = new PacketReader();
        private static readonly PacketWriter writer = new PacketWriter();
        private static readonly NetPacket packet = new NetPacket();
        private static uint random;
        private static int left;
        internal static float Loss;      // NetworkSession.SimulatedPacketLoss

        internal static bool Open() { return Native.NetOpen() != 0; }

        private static uint NextRandom()
        {
            if (random == 0) random = (((uint)Native.Ticks() * 2654435761u) ^ ((uint)Native.NetPort() << 16)) | 1;
            random ^= random << 13;
            random ^= random >> 17;
            random ^= random << 5;
            return random;
        }

        /// <summary>A session id or a token. Nobody may be able to work out the next one from those he has seen.</summary>
        internal static uint NewId()
        {
            Open();
            uint id = Native.NetRandom();
            return id != 0 ? id : NextRandom();
        }

        internal static PacketWriter Begin(NetPacketType type, uint id)
        {
            writer.Reset();
            writer.Write(Magic);
            writer.Write((byte)type);
            writer.Write(id);
            return writer;
        }

        private static bool Lost() { return Loss > 0f && NextRandom() % 1000 < (uint)(Loss * 1000f); }

        internal static void Send(uint ip, int port, PacketWriter w) { SendRaw(ip, port, w.ToArray()); }
        internal static void SendRaw(uint ip, int port, byte[] data) { if (!Lost()) Native.NetSend(ip, port, data, data.Length); }
        internal static void Broadcast(PacketWriter w)
        {
            byte[] data = w.ToArray();
            Native.NetBroadcast(data, data.Length);
        }

        internal static void SendLeave(uint ip, int port, uint session, uint token)
        {
            PacketWriter w = Begin(NetPacketType.Leave, session);
            w.Write(token);
            Send(ip, port, w);
        }

        /// <summary>Call before a loop of Receive: a flood of packets must not hold the game.</summary>
        internal static void BeginPoll() { left = MaxPerPoll; }

        /// <summary>The next packet of this protocol, or null.</summary>
        internal static NetPacket Receive()
        {
            while (left > 0)
            {
                left--;
                uint ip;
                int port;
                int n = Native.NetReceive(buffer, out ip, out port);
                if (n <= 0) return null;
                if (n < 9) continue;
                reader.Load(buffer, n);
                if (reader.ReadUInt32() != Magic) continue;
                packet.Type = (NetPacketType)reader.ReadByte();
                packet.Id = reader.ReadUInt32();
                packet.Ip = ip;
                packet.Port = port;
                packet.Reader = reader;
                return packet;
            }
            return null;
        }
    }

    internal sealed class NetMessage
    {
        internal byte[] Data;
        internal bool Reliable;
    }

    /// <summary>The state kept for one other machine.</summary>
    internal sealed class NetConnection
    {
        private const int MaxPart = 1100;              // below the Ethernet packet size with all headers
        private const int SendWindow = 48, ReceiveWindow = 256;
        private const int MaxMessage = 256 * 1024;
        private const int MaxWaiting = 8 * 1024 * 1024;      // bytes; far more than a game sends while the other side loads
        private const int PartOverhead = 100;                // what a part takes beside its data, about
        private const long KeepAlive = 500 * NetTransport.Millisecond;
        private const byte PartNone = 0, PartReliable = 1, PartReliableLast = 2, PartUnreliable = 3;

        private sealed class Part
        {
            internal int Number;
            internal byte[] Message;
            internal int Offset, Length;
            internal bool Last;
            internal long Sent;
            internal int Tries;
            internal bool Again;      // send at once
        }

        internal readonly uint Ip;
        internal readonly int Port;
        internal readonly byte Machine;
        internal readonly uint Token;      // from the Join packet
        internal byte[] Accepted;     // host: the answer, for when it was lost
        internal bool Heard;          // it has sent something since it joined
        internal bool Stuck;          // it goes on sending but does not acknowledge: drop it before the memory is full
        internal long LastReceived = Native.Ticks();
        internal readonly long Created = Native.Ticks();

        private readonly uint session;
        private readonly List<Part> unacknowledged = new List<Part>();
        private readonly Part[] early = new Part[ReceiveWindow];      // received ahead of a missing part
        private readonly Queue<NetMessage> messages = new Queue<NetMessage>();
        private readonly PacketWriter assembling = new PacketWriter();
        private int waiting;          // bytes in unacknowledged
        private int nextReliable, nextUnreliable, expected, lastUnreliable = -1;
        private bool mustAcknowledge, skipping;
        private long lastSent;
        private long roundtrip = 50 * NetTransport.Millisecond;

        internal NetConnection(uint ip, int port, byte machine, uint session, uint token)
        {
            Ip = ip;
            Port = port;
            Machine = machine;
            this.session = session;
            Token = token;
        }

        /// <summary>Not acknowledged, so a few copies.</summary>
        internal void SendLeave() { for (int n = 0; n < 3; n++) NetTransport.SendLeave(Ip, Port, session, Token); }

        internal NetMessage NextMessage() { return messages.Count > 0 ? messages.Dequeue() : null; }

        internal void SendReliable(byte[] message)
        {
            if (message.Length > MaxMessage) throw new NetworkException("Message too long.");
            if (waiting > MaxWaiting) Stuck = true;
            if (Stuck) return;
            int offset = 0;
            do
            {
                Part p = new Part();
                p.Number = nextReliable++;
                p.Message = message;
                p.Offset = offset;
                p.Length = Math.Min(MaxPart, message.Length - offset);
                offset += p.Length;
                p.Last = offset == message.Length;
                unacknowledged.Add(p);
                waiting += p.Length + PartOverhead;
                if (unacknowledged.Count <= SendWindow) Transmit(p, Native.Ticks());
            } while (offset < message.Length);
        }

        internal void SendUnreliable(byte[] message)
        {
            if (message.Length > MaxPart) { SendReliable(message); return; }
            SendPart(PartUnreliable, nextUnreliable++, message, 0, message.Length, Native.Ticks());
        }

        private void Transmit(Part p, long now)
        {
            p.Sent = now;
            p.Tries++;
            p.Again = false;
            SendPart(p.Last ? PartReliableLast : PartReliable, p.Number, p.Message, p.Offset, p.Length, now);
        }

        private void SendPart(byte kind, int number, byte[] data, int offset, int length, long now)
        {
            uint ahead = 0;
            for (int i = 0; i < 32; i++) if (early[(expected + 1 + i) % ReceiveWindow] != null) ahead |= 1u << i;
            PacketWriter w = NetTransport.Begin(NetPacketType.Data, session);
            w.Write(Token);
            w.Write(expected);
            w.Write(ahead);
            w.Write(kind);
            w.Write(number);
            if (length > 0) w.Write(data, offset, length);
            NetTransport.Send(Ip, Port, w);
            lastSent = now;
            mustAcknowledge = false;
        }

        /// <summary>A Data packet, after the token.</summary>
        internal void Receive(NetPacket p)
        {
            PacketReader r = p.Reader;
            int acknowledged = r.ReadInt32();
            uint ahead = r.ReadUInt32();
            byte kind = r.ReadByte();
            int number = r.ReadInt32();
            long now = Native.Ticks();
            Acknowledge(acknowledged, ahead, now);
            // It was silent (loading a level) and its receive buffer overflowed: do not wait for the timers.
            if (now - LastReceived > NetTransport.Second)
                for (int i = 0; i < unacknowledged.Count && i < SendWindow; i++) unacknowledged[i].Again = true;
            LastReceived = now;
            Heard = true;
            if (kind == PartNone) return;
            byte[] data = r.ReadBytes(r.Length - r.Position);

            if (kind == PartUnreliable)
            {
                if (number <= lastUnreliable) return;
                lastUnreliable = number;
                Deliver(data, false);
                return;
            }
            if (kind != PartReliable && kind != PartReliableLast) return;
            mustAcknowledge = true;
            if (number < expected || number >= expected + ReceiveWindow) return;
            Part part = new Part();
            part.Message = data;
            part.Last = kind == PartReliableLast;
            early[number % ReceiveWindow] = part;
            while ((part = early[expected % ReceiveWindow]) != null)
            {
                early[expected % ReceiveWindow] = null;
                expected++;
                if (assembling.Length + part.Message.Length > MaxMessage) skipping = true;      // no such message is ever sent
                if (!skipping) assembling.Write(part.Message);
                if (!part.Last) continue;
                if (!skipping) Deliver(assembling.ToArray(), true);
                assembling.Reset();
                skipping = false;
            }
        }

        private void Deliver(byte[] data, bool reliable)
        {
            NetMessage m = new NetMessage();
            m.Data = data;
            m.Reliable = reliable;
            messages.Enqueue(m);
        }

        private void Acknowledge(int next, uint ahead, long now)
        {
            if (next < 0 || next > nextReliable) return;
            for (int i = 0; i < unacknowledged.Count && i < SendWindow; )
            {
                Part p = unacknowledged[i];
                int bit = p.Number - next - 1;
                if (p.Tries == 0 || (p.Number >= next && (bit < 0 || bit > 31 || (ahead & (1u << bit)) == 0))) { i++; continue; }
                if (p.Tries == 1) roundtrip += (Math.Min(now - p.Sent, NetTransport.Second) - roundtrip) / 8;
                unacknowledged.RemoveAt(i);
                waiting -= p.Length + PartOverhead;
            }
            // what is missing although later parts arrived was lost
            int newest = next;
            for (int bit = 0; bit < 32; bit++) if ((ahead & (1u << bit)) != 0) newest = next + 1 + bit;
            for (int i = 0; i < unacknowledged.Count && i < SendWindow && unacknowledged[i].Number < newest; i++)
                if (now - unacknowledged[i].Sent > roundtrip) unacknowledged[i].Again = true;
        }

        internal void Update(long now)
        {
            long wait = 2 * roundtrip + 40 * NetTransport.Millisecond;
            if (wait > NetTransport.Second) wait = NetTransport.Second;
            for (int i = 0; i < unacknowledged.Count && i < SendWindow; i++)
            {
                Part p = unacknowledged[i];
                if (p.Tries == 0 || p.Again || now - p.Sent > wait * Math.Min(p.Tries, 4)) Transmit(p, now);
            }
            if (mustAcknowledge || now - lastSent > KeepAlive) SendPart(PartNone, 0, null, 0, 0, now);
        }
    }
}
