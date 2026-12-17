// Play between different houses: every machine sends only to a relay, which passes packets between the
// host and the other members of one room. This layer sits between NetTransport and the socket. Member N
// of the room has the address 240.0.0.N here, so sessions and encryption see an ordinary machine.
//
// Every packet to and from the relay: "CMR1", byte type, then
//   1 Hello      room 16, nonce 16, tag 16
//   2 Challenge  challenge 24, tag 16
//   3 Prove      room 16, nonce 16, challenge 24, tag 16        from the address that the Challenge was sent to
//   4 Welcome    own number 1, tag 16
//   5 Data       other member 1, number 8, packet, tag 16       member 0 and no packet: a sign of life
//   6 Version    the relay speaks another version
// The tags are keyed BLAKE2b, made with the member key, and those of Data with keys that are new after each
// Welcome. The relay cannot read the packets in Data: they are encrypted by then.
using System;

namespace Microsoft.Xna.Framework.Net
{
    internal static class NetRelay
    {
        internal const int Port = 3174;
        private const uint Members = 0xF0000000;      // 240.0.0.0
        internal static NetRelayLink link;            // null: no relay

        /// <summary>Such an address exists in this program only: no packet from the network has it.</summary>
        internal static bool IsMember(uint ip) { return ip >> 28 == 15; }
        internal static uint AddressOf(byte member) { return Members | member; }

        /// <summary>
        /// Reach the room in this value of a join ticket, "IPv4:port,room,member key", for this session until
        /// Stop: as its host, or before joining it. Players in the same network stay connected as they are.
        /// False: malformed, and nothing has changed.
        /// </summary>
        internal static bool Use(string value, uint session)
        {
            NetRelayLink l = NetRelayLink.Parse(value);
            if (l == null) return false;
            if (link != null && link.IsSame(l)) l.Wipe();
            else
            {
                if (link != null) link.Wipe();
                link = l;
                Native.Log("net: relay: connecting");
            }
            link.Session = session;
            return true;
        }

        /// <summary>The session is over. Does nothing if the relay is in use for another one.</summary>
        internal static void Stop(uint session)
        {
            if (link == null || link.Session != session) return;
            link.Wipe();
            link = null;
            Native.Log("net: relay: left the room");
        }

        /// <summary>A session begins: the relay of a join that the game gave up is not needed any more.</summary>
        internal static void StopOthers(uint session) { if (link != null && link.Session != session) Stop(link.Session); }

        internal static void Update() { if (link != null) link.Update(Native.Ticks()); }
        internal static void Send(uint ip, byte[] data) { if (link != null) link.Send((byte)ip, data, data.Length); }

        /// <summary>For each packet from the network. False: not for the session. A packet that came through
        /// the relay is unwrapped, and its sender is the member's address.</summary>
        internal static bool Receive(byte[] buffer, ref int length, ref uint ip, ref int port)
        {
            if (IsMember(ip)) return false;
            if (link == null || !link.IsRelay(ip, port)) return true;
            byte member = link.Receive(buffer, ref length);
            if (member == 0) return false;
            ip = AddressOf(member);
            port = Port;
            return true;
        }
    }

    internal sealed class NetRelayLink
    {
        private const byte Hello = 1, Challenge = 2, Prove = 3, Welcome = 4, Data = 5, Version = 6;
        private const int HeaderSize = 5, IdSize = 16, ChallengeSize = 24, TagSize = NetCrypto.TagSize;
        private const int TextAt = 14;
        internal const int Overhead = TextAt + TagSize, MaxPacket = 1400;
        private const long AskAfter = 1 * NetTransport.Second;       // heard nothing: is the relay there?
        private const long LostAfter = 3 * NetTransport.Second;      // bind again: the relay or this address is new
        private const long SendAtLeast = 5 * NetTransport.Second;    // or a router forgets this machine
        private const long RepeatEvery = 250 * NetTransport.Millisecond, RepeatLater = 2 * NetTransport.Second;
        private const long Attempt = 5 * NetTransport.Second;        // a challenge is good for 10

        internal uint Session;
        private uint ip;
        private int port;
        private byte[] room, key;

        private byte[] nonce, challenge;             // while connecting
        private long began, tried;
        private int attempts;
        private bool versionLogged;

        private byte[] sending, receiving;           // null until the first Welcome
        private long next, highest, heard, sent, asked, updated = Native.Ticks();
        private readonly long[] seen = new long[NetKeys.Window];      // the number of the last packet with this remainder
        private readonly byte[] frame = new byte[MaxPacket], tag = new byte[TagSize];

        internal bool Connected { get { return sending != null; } }
        internal bool IsRelay(uint ip, int port) { return this.ip == ip && this.port == port; }

        // ---- the ticket's value

        internal static NetRelayLink Parse(string s)
        {
            if (s == null) return null;
            NetRelayLink l = new NetRelayLink();
            int at = 0;
            for (int i = 0; i < 4; i++)
            {
                int part = Number(s, ref at, i < 3 ? '.' : ':', 255);
                if (part < 0) return null;
                l.ip = (l.ip << 8) | (uint)part;
            }
            l.port = Number(s, ref at, ',', 65535);
            if (l.port < 1 || l.ip >> 24 == 0 || l.ip >> 24 >= 224) return null;      // nobody's, many machines', and a member's
            if (s.Length != at + 2 * IdSize + 1 + 2 * NetCrypto.KeySize || s[at + 2 * IdSize] != ',') return null;
            l.room = Hex(s, at, IdSize);
            l.key = Hex(s, at + 2 * IdSize + 1, NetCrypto.KeySize);
            return l.room == null || l.key == null ? null : l;
        }
        private static int Number(string s, ref int at, char end, int most)
        {
            int v = 0, start = at;
            for (; at < s.Length && at - start < 6; at++)
            {
                if (s[at] == end) { at++; return at - 1 > start && v <= most ? v : -1; }
                if (s[at] < '0' || s[at] > '9') return -1;
                v = 10 * v + (s[at] - '0');
            }
            return -1;
        }
        private static byte[] Hex(string s, int at, int size)
        {
            byte[] b = new byte[size];
            for (int i = 0; i < 2 * size; i++)
            {
                char c = s[at + i];
                int d = c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
                if (d < 0) return null;
                b[i / 2] = (byte)(b[i / 2] << 4 | d);
            }
            return b;
        }

        internal bool IsSame(NetRelayLink other) { return IsRelay(other.ip, other.port) && Equal(room, other.room) && Equal(key, other.key); }
        private static bool Equal(byte[] a, byte[] b)
        {
            int d = 0;
            for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i];
            return d == 0;
        }

        internal void Wipe()
        {
            NativeCrypto.Wipe(key);
            NativeCrypto.Wipe(sending);
            NativeCrypto.Wipe(receiving);
            sending = receiving = null;
        }

        // ---- connecting

        private static readonly byte[] magic = { (byte)'C', (byte)'M', (byte)'R', (byte)'1' };
        private static void Header(byte[] packet, byte type)
        {
            Array.Copy(magic, packet, 4);
            packet[4] = type;
        }

        /// <summary>Call often: connects, and connects again when the relay has been silent.</summary>
        internal void Update(long now)
        {
            // while this machine was loading it could not listen
            long away = now - updated;
            updated = now;
            if (away > NetTransport.Second) { heard += away; nonce = null; }

            if (sending != null && now - heard <= LostAfter)
            {
                nonce = null;
                if ((now - heard > AskAfter && now - asked > AskAfter) || now - sent > SendAtLeast) { asked = now; Send(0, null, 0); }
                return;
            }
            if (nonce == null || now - began > Attempt)
            {
                challenge = null;
                nonce = NetCrypto.Random(IdSize);
                if (nonce == null) return;
                began = now;
                tried = 0;
                if (++attempts == 2) Native.Log("net: relay: no answer yet");
            }
            if (tried != 0 && now - tried < (attempts <= 4 ? RepeatEvery : RepeatLater)) return;
            tried = now;
            SendRequest();
        }

        private void SendRequest()
        {
            byte[] p = new byte[HeaderSize + 2 * IdSize + (challenge == null ? 0 : ChallengeSize) + TagSize];
            Header(p, challenge == null ? Hello : Prove);
            Array.Copy(room, 0, p, HeaderSize, IdSize);
            Array.Copy(nonce, 0, p, HeaderSize + IdSize, IdSize);
            if (challenge != null) Array.Copy(challenge, 0, p, HeaderSize + 2 * IdSize, ChallengeSize);
            int clear = p.Length - TagSize;
            byte[] t = new NetHash(challenge == null ? "CMR1 hello" : "CMR1 prove").Add(p, 0, clear).Finish(key, TagSize);
            Array.Copy(t, 0, p, clear, TagSize);
            Native.NetSend(ip, port, p, p.Length);
        }

        private void TakeChallenge(byte[] p, int length)
        {
            const int Clear = HeaderSize + ChallengeSize;
            if (nonce == null || challenge != null || length != Clear + TagSize) return;
            byte[] t = new NetHash("CMR1 challenge").Add(room).Add(nonce).Add(p, 0, Clear).Finish(key, TagSize);
            if (NativeCrypto.Equal16(t, 0, p, Clear) == 0) return;
            challenge = new byte[ChallengeSize];
            Array.Copy(p, HeaderSize, challenge, 0, ChallengeSize);
            tried = Native.Ticks();
            SendRequest();
        }

        private void TakeWelcome(byte[] p, int length)
        {
            const int Clear = HeaderSize + 1;
            if (nonce == null || challenge == null || length != Clear + TagSize) return;
            byte[] t = new NetHash("CMR1 welcome").Add(room).Add(nonce).Add(challenge).Add(p, 0, Clear).Finish(key, TagSize);
            if (NativeCrypto.Equal16(t, 0, p, Clear) == 0) return;
            byte[] both = new NetHash("CMR1 data").Add(room).Add(nonce).Add(challenge).Finish(key, 2 * NetCrypto.KeySize);
            NativeCrypto.Wipe(sending);
            NativeCrypto.Wipe(receiving);
            sending = new byte[NetCrypto.KeySize];
            receiving = new byte[NetCrypto.KeySize];
            Array.Copy(both, 0, sending, 0, NetCrypto.KeySize);
            Array.Copy(both, NetCrypto.KeySize, receiving, 0, NetCrypto.KeySize);
            NativeCrypto.Wipe(both);
            next = 1;
            highest = 0;
            Array.Clear(seen, 0, seen.Length);
            nonce = challenge = null;
            attempts = 0;
            heard = sent = Native.Ticks();
            Native.Log("net: relay: connected as member " + p[HeaderSize].ToString());
        }

        // ---- packets

        /// <summary>Lost if there is no connection yet: the session repeats what matters.</summary>
        internal void Send(byte member, byte[] data, int length)
        {
            if (sending == null || length > MaxPacket - Overhead) return;
            Header(frame, Data);
            frame[HeaderSize] = member;
            for (int i = 0; i < 8; i++) frame[HeaderSize + 1 + i] = (byte)(next >> (8 * i));
            next++;
            if (length > 0) Array.Copy(data, 0, frame, TextAt, length);
            NativeCrypto.Hash(tag, TagSize, sending, frame, TextAt + length);
            Array.Copy(tag, 0, frame, TextAt + length, TagSize);
            sent = Native.Ticks();
            Native.NetSend(ip, port, frame, length + Overhead);
        }

        /// <summary>A packet from the relay's address: the member who sent what is in it and now stands at the start
        /// of the buffer. 0: nothing for the session.</summary>
        internal byte Receive(byte[] p, ref int length)
        {
            if (length < HeaderSize) return 0;
            for (int i = 0; i < 4; i++) if (p[i] != magic[i]) return 0;
            switch (p[4])
            {
                case Challenge: TakeChallenge(p, length); return 0;
                case Welcome: TakeWelcome(p, length); return 0;
                case Data: break;
                case Version:
                    // anybody can have sent this, so it changes nothing
                    if (sending == null && !versionLogged) Native.Log("net: relay: it seems to speak another version");
                    versionLogged = true;
                    return 0;
                default: return 0;
            }
            if (receiving == null || length < Overhead) return 0;
            int end = length - TagSize;
            NativeCrypto.Hash(tag, TagSize, receiving, p, end);
            if (NativeCrypto.Equal16(tag, 0, p, end) == 0) return 0;
            long number = (long)NetHandshake.ReadToken(p, HeaderSize + 1);
            if (number < 1 || number <= highest - seen.Length || seen[(int)(number % seen.Length)] == number) return 0;
            seen[(int)(number % seen.Length)] = number;
            if (number > highest) highest = number;
            heard = Native.Ticks();
            byte member = p[HeaderSize];      // read before the text moves over it
            length = end - TextAt;
            Array.Copy(p, TextAt, p, 0, length);
            return member;
        }
    }
}
