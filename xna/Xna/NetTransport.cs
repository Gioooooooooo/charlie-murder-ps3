// The wire protocol under NetworkSession. Numbers are little-endian. Every UDP packet starts with
//   "CMN3"  byte type  uint id   (id = the session, or the search for Find / Found)
// and goes on with
//   Find    byte round, properties [, room tag 16]                   in the clear: it looks for a game
//   Found   byte round, uint session, S 32, properties [, room tag 16]    in the clear: it names nobody
//   Join    token 8, C 32, {gone proof 16, players} always 112, tag 16, proof 16
//   Accept  token 8, H 32, check 16, {gone proof 16, machine, size, state, player list}, tag 16
//   Data    token 8, number 8, {acknowledgements, part}, tag 16
//   Leave   token 8, number 8, {}, tag 16
//   Refuse  token 8, proof 16
//   Cancel  token 8, secret 16, proof 16
//   Gone    token 8, gone proof 16
// {} is encrypted. Everything before it in the packet is authenticated with it. S, C and H are X25519
// public keys. NetCrypto.cs has the keys, docs/NETPLAY.md the reasons.
//   Join to Gone carry a token that the joining side makes up, the hash of a secret. Cancel shows that
//   secret, so only the sender of a Join can take it back.
//   The proofs of Join, Refuse and Cancel are made with the room key, or by an invited player with the
//   session's invite secret. In an open game those made with the room key prove nothing. An Accept therefore still counts for a moment after a Refuse.
//   Gone is for Data of a session that its receiver does not know, after a restart or a lost Leave. The
//   receiver of Gone learned the proof when the connection was made.
// Data belongs to a NetConnection, which numbers, acknowledges and resends the reliable messages,
// splits long ones, and delivers them in order. Unreliable messages are sent once, and one that
// arrives after a newer one is dropped.
using System;
using System.Collections.Generic;

namespace Microsoft.Xna.Framework.Net
{
    internal enum NetPacketType : byte { Find = 1, Found, Join, Accept, Refuse, Leave, Data, Cancel, Gone }

    internal sealed class NetPacket
    {
        internal NetPacketType Type;
        internal uint Id;
        internal uint Ip;
        internal int Port;
        internal byte[] Data;              // the whole packet, Length bytes; valid until the next Receive
        internal int Length;
        internal PacketReader Reader;      // after the header; valid until the next Receive
        /// <summary>The reader gets the bytes from start to end, which have been decrypted.</summary>
        internal void Load(int start, int end) { Reader.Load(Data, end); Reader.Position = start; }
    }

    internal static class NetTransport
    {
        internal const long Millisecond = 10000, Second = 1000 * Millisecond;
        private const uint Magic = 0x334E4D43;      // "CMN3" as written
        internal const string Protocol = "CMN3";    // the same, for CellLink's files
        private const int MaxPerPoll = 500;         // packets; more wait for the next frame
        private const int MaxReplies = 64;          // per poll, to packets that prove nothing
        private static readonly byte[] buffer = new byte[2048];
        private static readonly PacketReader reader = new PacketReader();
        private static readonly PacketWriter writer = new PacketWriter();
        private static readonly NetPacket packet = new NetPacket();
        private static uint random;
        private static int left, replies;
        internal static float Loss;      // NetworkSession.SimulatedPacketLoss

        internal static bool Open() { return Native.NetOpen() != 0; }

        /// <summary>For SimulatedPacketLoss only: anybody could predict it.</summary>
        private static uint NextRandom()
        {
            if (random == 0) random = (((uint)Native.Ticks() * 2654435761u) ^ ((uint)Native.NetPort() << 16)) | 1;
            random ^= random << 13;
            random ^= random >> 17;
            random ^= random << 5;
            return random;
        }

        internal static uint ToId(byte[] b) { return (uint)(b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24)); }

        internal static PacketWriter Begin(NetPacketType type, uint id)
        {
            writer.Reset();
            writer.Write(Magic);
            writer.Write((byte)type);
            writer.Write(id);
            return writer;
        }

        private static bool Lost() { return Loss > 0f && NextRandom() % 1000 < (uint)(Loss * 1000f); }

        internal static void SendRaw(uint ip, int port, byte[] data)
        {
            if (Lost()) return;
            if (NetRelay.IsMember(ip)) NetRelay.Send(ip, data); else Native.NetSend(ip, port, data, data.Length);
        }
        internal static void Broadcast(PacketWriter w)
        {
            byte[] data = w.ToArray();
            Native.NetBroadcast(data, data.Length);
        }

        /// <summary>An answer to somebody who may be anybody: a flood of questions gets few.</summary>
        internal static void Reply(NetPacket to, byte[] data) { if (replies-- > 0) SendRaw(to.Ip, to.Port, data); }
        internal static void Reply(NetPacket to, NetPacketType type, ulong token, byte[] value)
        {
            PacketWriter w = Begin(type, to.Id);
            w.Write(token);
            if (value != null) w.Write(value);
            Reply(to, w.ToArray());
        }

        /// <summary>Call before a loop of Receive: a flood of packets must not hold the game.</summary>
        internal static void BeginPoll() { left = MaxPerPoll; replies = MaxReplies; NetJoining.WipeOld(Native.Ticks()); NetRelay.Update(); }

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
                if (!NetRelay.Receive(buffer, ref n, ref ip, ref port) || n < 9) continue;
                reader.Load(buffer, n);
                if (reader.ReadUInt32() != Magic) continue;
                packet.Type = (NetPacketType)reader.ReadByte();
                packet.Id = reader.ReadUInt32();
                packet.Ip = ip;
                packet.Port = port;
                packet.Data = buffer;
                packet.Length = n;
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
        private const int MaxPart = 1100;              // at most 1182 bytes with all headers; Ethernet takes 1500
        internal const int ClearSize = 25;             // header, token, number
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

        internal uint Ip;
        internal int Port;
        internal readonly uint JoinedFrom;      // the address that got the Accept
        internal readonly byte Machine;
        internal readonly ulong Token;     // from the Join packet
        internal readonly byte[] GoneProof;      // what the other side shows if it has lost this connection
        internal byte[] Accepted, Join;      // host: the answer, for when it was lost, and what it answers
        private int atAddress, elsewhere;    // host: genuine packets from Ip and Port, and since then from other places
        private const int SettledAfter = 20;
        internal long Contested;      // host: since when somebody else at this address wants to join
        internal bool Invited;        // host: its Join may use private slots
        internal bool Heard;          // it has sent something since it joined
        internal bool Stuck;          // it goes on sending but does not acknowledge: drop it before the memory is full
        internal long LastReceived = Native.Ticks();
        internal readonly long Created = Native.Ticks();

        private readonly uint session;
        internal readonly NetKeys keys;
        private readonly List<Part> unacknowledged = new List<Part>();
        private readonly Part[] early = new Part[ReceiveWindow];      // received ahead of a missing part
        private readonly Queue<NetMessage> messages = new Queue<NetMessage>();
        private readonly PacketWriter assembling = new PacketWriter();
        private int waiting;          // bytes in unacknowledged
        private int nextReliable, nextUnreliable, lastUnreliable = -1;
        internal int expected;        // the number of the next reliable part
        private bool mustAcknowledge, skipping;
        private long lastSent;
        private long roundtrip = 50 * NetTransport.Millisecond;

        internal NetConnection(uint ip, int port, byte machine, uint session, ulong token, NetKeys keys, byte[] goneProof)
        {
            Ip = JoinedFrom = ip;
            Port = port;
            Machine = machine;
            this.session = session;
            Token = token;
            this.keys = keys;
            GoneProof = goneProof;
            if (goneProof.Length != NetCrypto.TagSize) throw new NetworkException("Invalid proof.");
        }

        internal PacketWriter Begin(NetPacketType type)
        {
            PacketWriter w = NetTransport.Begin(type, session);
            w.Write(Token);
            w.Write(keys.Next);
            return w;
        }
        internal byte[] Seal(PacketWriter w)
        {
            w.Write(noTag);
            byte[] packet = w.ToArray();
            keys.Seal(packet, ClearSize);
            return packet;
        }
        private static readonly byte[] noTag = new byte[NetCrypto.TagSize];

        /// <summary>A Data or Leave packet, after the token. False if it is not genuine or a copy: then
        /// nothing at all has changed. Otherwise its reader stands at the text.</summary>
        internal bool Open(NetPacket p)
        {
            if (p.Length < ClearSize + NetCrypto.TagSize) return false;
            bool here = p.Ip == Ip && p.Port == Port;
            if (!here && Machine == NetworkSession.HostMachine) return false;
            long number = p.Reader.ReadInt64();
            if (!keys.Open(p.Data, ClearSize, p.Length, number)) return false;
            // Somebody can send copies of the player's packets from his own address, and one may arrive before the
            // original. So the first packets decide where the player is, and later it takes many in a row to
            // move him. If copies have moved him, his own next packets move him back.
            if (here) { atAddress++; elsewhere = 0; }
            else if (keys.IsNewest(number) && (atAddress < SettledAfter || ++elsewhere >= SettledAfter))
            {
                Ip = p.Ip;
                Port = p.Port;
                atAddress = 1;
                elsewhere = 0;
            }
            p.Load(ClearSize, p.Length - NetCrypto.TagSize);
            return true;
        }

        /// <summary>Not acknowledged, so a few copies.</summary>
        internal void SendLeave() { for (int n = 0; n < 3 && keys.Usable; n++) NetTransport.SendRaw(Ip, Port, Seal(Begin(NetPacketType.Leave))); }

        /// <summary>The connection is over and its keys are wiped. Returns one more Leave, for later, or null.</summary>
        internal byte[] Close()
        {
            byte[] farewell = keys.Usable ? Seal(Begin(NetPacketType.Leave)) : null;
            keys.Wipe();
            return farewell;
        }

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
            if (!keys.Usable) { Stuck = true; return; }
            uint ahead = 0;
            for (int i = 0; i < 32; i++) if (early[(expected + 1 + i) % ReceiveWindow] != null) ahead |= 1u << i;
            PacketWriter w = Begin(NetPacketType.Data);
            w.Write(expected);
            w.Write(ahead);
            w.Write(kind);
            w.Write(number);
            if (length > 0) w.Write(data, offset, length);
            NetTransport.SendRaw(Ip, Port, Seal(w));
            lastSent = now;
            mustAcknowledge = false;
        }

        /// <summary>A Data packet that Open has accepted.</summary>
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
            Accepted = Join = null;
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
