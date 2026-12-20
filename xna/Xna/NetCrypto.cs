// Encryption of the session traffic (wire format CMN3: see the table in NetTransport.cs, and
// docs/NETPLAY.md for what it protects against and what it does not).
//
//   Found    carries the session's public key S. Its secret half lives as long as the session.
//   Join     carries a fresh public key C. The names behind it are sealed with a key from X25519(C, S).
//   Accept   carries a fresh public key H. It and everything later is sealed with two keys, one for each
//            direction, from X25519(C, S) and X25519(C, H): after both fresh secrets are wiped, nobody can
//            work these keys out again.
//
// The room key goes into every derivation. It is all zero in an open LAN game; with a real one, only
// who knows it can make a Join that the host looks at, or an Accept that the client believes.
// A host also takes the invite secret of its session in place of the room key: 32 random bytes that only
// CellLink's files carry (NetCellLink.cs). Both sides then use it for everything that the room key does.
//
// Every hash starts with a label of its own, so that a value made for one purpose fits no other.
using System;
using System.Collections.Generic;
using Cil2C.Runtime;

namespace Microsoft.Xna.Framework.Net
{
    internal static class NativeCrypto
    {
        [RuntimeImport("xna_crypto_wipe")] internal static extern void Wipe(byte[] secret);
        [RuntimeImport("xna_crypto_equal")] internal static extern int Equal16(byte[] a, int aOffset, byte[] b, int bOffset);
        [RuntimeImport("xna_crypto_public_key")] internal static extern void PublicKey(byte[] publicKey, byte[] secret);
        [RuntimeImport("xna_crypto_exchange")] internal static extern int Exchange(byte[] shared, byte[] secret, byte[] theirs, int theirsOffset);
        [RuntimeImport("xna_crypto_hash")] internal static extern void Hash(byte[] hash, int size, byte[] key, byte[] message, int length);
        [RuntimeImport("xna_crypto_seal")] internal static extern void Seal(byte[] packet, int clear, int length, byte[] key, long counter);
        [RuntimeImport("xna_crypto_open")] internal static extern int Open(byte[] packet, int clear, int length, byte[] key, long counter);
    }

    /// <summary>The input of one keyed BLAKE2b: a label of 16 bytes, then parts whose sizes never vary
    /// in a way that two different inputs could look the same. Used once; Finish wipes it.</summary>
    internal sealed class NetHash
    {
        private readonly byte[] data = new byte[512];
        private int length = 16;
        internal NetHash(string label) { for (int i = 0; i < label.Length; i++) data[i] = (byte)label[i]; }
        internal NetHash Add(byte[] part) { return Add(part, 0, part.Length); }
        internal NetHash Add(byte[] part, int offset, int count)
        {
            Array.Copy(part, offset, data, length, count);
            length += count;
            return this;
        }
        internal NetHash Add(ulong v)
        {
            for (int i = 0; i < 8; i++) data[length++] = (byte)(v >> (8 * i));
            return this;
        }
        internal byte[] Finish(byte[] key, int size)
        {
            byte[] hash = new byte[size];
            NativeCrypto.Hash(hash, size, key, data, length);
            NativeCrypto.Wipe(data);
            return hash;
        }
    }

    internal static class NetCrypto
    {
        internal const int KeySize = 32, TagSize = 16;
        internal static readonly byte[] NoKey = new byte[KeySize];
        private static byte[] room = NoKey;

        /// <summary>
        /// The secret of a private game, for what this program searches, joins or hosts from now on. Null: an
        /// open game. Both sides must have the same one. It must be 32 random bytes, not a password: who
        /// records a Join can try out short ones.
        /// </summary>
        internal static void SetRoomKey(byte[] key)
        {
            if (key != null && key.Length != KeySize) throw new ArgumentException("A room key has 32 bytes.");
            if (room != NoKey) NativeCrypto.Wipe(room);
            room = Copy(key);
        }
        /// <summary>A copy: a session keeps its own when SetRoomKey is called for the next one.</summary>
        internal static byte[] RoomKey() { return Copy(room); }
        internal static byte[] Copy(byte[] key)
        {
            int any = 0;
            for (int i = 0; key != null && i < KeySize; i++) any |= key[i];
            if (any == 0) return NoKey;
            byte[] copy = new byte[KeySize];
            Array.Copy(key, copy, KeySize);
            return copy;
        }
        internal static void Wipe(byte[] secret) { if (secret != NoKey) NativeCrypto.Wipe(secret); }

        /// <summary>From the system's generator, or null: then there is no secret and so no session.</summary>
        internal static byte[] Random(int size)
        {
            byte[] r = new byte[size];
            int any = 0;
            if (Native.NetRandom(r) != 0) for (int i = 0; i < size; i++) any |= r[i];
            if (any != 0) return r;
            Native.Log("net: the system gives no random numbers, so no session is possible");
            return null;
        }

        /// <summary>A search in a room, and the answer to it, end with a proof of the room key. In an open game they do not.</summary>
        internal static void AddRoomTag(PacketWriter w, byte[] room)
        {
            if (room != NoKey) w.Write(new NetHash("CMN3 search").Add(w.ToArray()).Finish(room, TagSize));
        }
        /// <summary>Whether the rest of the packet, after its properties, is what this room's packets have there.</summary>
        internal static bool CheckRoomTag(NetPacket p, byte[] room)
        {
            int at = p.Reader.Position;
            if (room == NoKey) return at == p.Length;
            return at == p.Length - TagSize &&
                NativeCrypto.Equal16(new NetHash("CMN3 search").Add(p.Data, 0, at).Finish(room, TagSize), 0, p.Data, at) != 0;
        }

        /// <summary>
        /// What a machine says after it was restarted and has lost its keys: it knows nothing of this session.
        /// Only it can make this, from a secret that it keeps on its disk, and it tells the other side the
        /// value while the connection is set up. Nobody can ask for it while the connection lives: a host does
        /// not answer for its own session, a client not for its own token, and it is bound to this program's
        /// port because another program on the same PC has the same secret.
        /// If there is no such secret, a value that nobody can ever show; null if even that is impossible.
        /// </summary>
        internal static byte[] GoneProof(uint session, ulong token)
        {
            byte[] key = new byte[KeySize];
            if (Native.NetInstallKey(key) == 0) return Random(TagSize);
            byte[] proof = new NetHash("CMN3 gone").Add(session).Add(token).Add((ulong)Native.NetPort()).Finish(key, TagSize);
            NativeCrypto.Wipe(key);
            return proof;
        }
    }

    /// <summary>The keys of one connection: they seal what is sent and open what arrives, each packet once.</summary>
    internal sealed class NetKeys
    {
        internal const int Window = 1024;      // packets; an older one could not be told from a copy
        internal byte[] sending, receiving;     // null once wiped
        private long next = 1;                 // 0 was Accept
        private long highest;
        private readonly long[] seen = new long[Window];      // the number of the last packet with this remainder

        internal NetKeys(byte[] sending, byte[] receiving) { this.sending = sending; this.receiving = receiving; }

        /// <summary>False: no packet may be sealed any more.</summary>
        internal bool Usable { get { return sending != null && next < long.MaxValue; } }
        internal bool IsNewest(long number) { return number == highest; }
        internal long Next { get { return next; } set { next = value; } }
        internal void Seal(byte[] packet, int clear)
        {
            if (!Usable) throw new InvalidOperationException("No key.");
            NativeCrypto.Seal(packet, clear, packet.Length, sending, next++);
        }

        internal void SealAccept(byte[] accept) { NativeCrypto.Seal(accept, NetHandshake.AcceptTextAt, accept.Length, sending, 0); }
        internal bool OpenAccept(NetPacket p)
        {
            if (NativeCrypto.Open(p.Data, NetHandshake.AcceptTextAt, p.Length, receiving, 0) == 0) return false;
            p.Load(NetHandshake.AcceptTextAt, p.Length - NetCrypto.TagSize);
            return true;
        }

        private bool IsNew(long number) { return number > 0 && number > highest - Window && seen[(int)(number % Window)] != number; }

        /// <summary>False, and nothing has changed, unless the other side made this packet and it is here for the first time.</summary>
        internal bool Open(byte[] packet, int clear, int length, long number)
        {
            if (receiving == null || !IsNew(number) || NativeCrypto.Open(packet, clear, length, receiving, number) == 0) return false;
            seen[(int)(number % Window)] = number;
            if (number > highest) highest = number;
            return true;
        }

        internal void Wipe()
        {
            NativeCrypto.Wipe(sending);
            NativeCrypto.Wipe(receiving);
            sending = receiving = null;
        }
    }

    /// <summary>What both sides compute from the same values.</summary>
    internal abstract class NetHandshake
    {
        // Join: header 9, token 8, C 32 | sealed text 112, tag 16 | proof 16
        internal const int TokenAt = 9, KeyAt = 17, JoinTextAt = 49, JoinText = 112, JoinProofAt = JoinTextAt + JoinText + 16;
        internal const int JoinSize = JoinProofAt + 16;
        // Accept: header 9, token 8, H 32, check 16 | sealed text, tag 16
        internal const int AcceptCheckAt = 49, AcceptTextAt = 65;

        internal uint Session;
        internal byte[] SessionKey = new byte[NetCrypto.KeySize];      // S
        protected byte[] secret, room;
        protected byte[] shared, joinKey, checkKey;      // of the Join at hand

        /// <summary>From X25519(C, S), with the clear part of the Join.</summary>
        protected void DeriveJoinKeys(byte[] join)
        {
            byte[] both = new NetHash("CMN3 join").Add(shared).Add(SessionKey).Add(join, 0, JoinTextAt).Finish(room, 64);
            joinKey = Half(both, 0);
            checkKey = Half(both, 32);
            NativeCrypto.Wipe(both);
        }
        /// <summary>Without a key exchange: whether this Join is worth one.</summary>
        protected byte[] Proof(byte[] join) { return new NetHash("CMN3 proof").Add(SessionKey).Add(join, 0, JoinProofAt).Finish(room, 16); }
        /// <summary>Behind the token of a Refuse. In an open game anybody can make it.</summary>
        protected byte[] RefusalProof(byte[] join) { return new NetHash("CMN3 refuse").Add(join, 0, JoinSize).Finish(room, 16); }
        /// <summary>Behind token and secret of a Cancel, so that strangers cannot fill the host's list of them.</summary>
        protected byte[] CancelProof(byte[] cancel) { return new NetHash("CMN3 cancel").Add(cancel, 0, KeyAt + 16).Finish(room, 16); }
        /// <summary>The same for Accept: only who knows S's secret half can make it.</summary>
        protected byte[] Check(byte[] join, byte[] accept)
        {
            return new NetHash("CMN3 accept").Add(join, 0, JoinSize).Add(accept, 0, AcceptCheckAt).Finish(checkKey, 16);
        }
        protected NetKeys DeriveKeys(byte[] fresh, byte[] join, byte[] accept, bool host)
        {
            byte[] both = new NetHash("CMN3 data").Add(shared).Add(fresh).Add(SessionKey).Add(join, 0, JoinSize).Add(accept, 0, AcceptCheckAt).Finish(room, 64);
            byte[] toHost = Half(both, 0), toClient = Half(both, 32);
            NativeCrypto.Wipe(both);
            return host ? new NetKeys(toClient, toHost) : new NetKeys(toHost, toClient);
        }
        private static byte[] Half(byte[] both, int offset)
        {
            byte[] half = new byte[NetCrypto.KeySize];
            Array.Copy(both, offset, half, 0, half.Length);
            return half;
        }

        internal void WipeJoin()
        {
            NativeCrypto.Wipe(shared);
            NativeCrypto.Wipe(joinKey);
            NativeCrypto.Wipe(checkKey);
        }
        internal virtual void Wipe()
        {
            WipeJoin();
            NativeCrypto.Wipe(secret);
            NetCrypto.Wipe(room);
            secret = null;
        }

        /// <summary>Who knows this value sent the Join with this token: it takes a Join back.</summary>
        internal static ulong TokenOf(byte[] data, int cancelAt)
        {
            byte[] h = new NetHash("CMN3 token").Add(data, cancelAt, 16).Finish(NetCrypto.NoKey, 16);
            return ReadToken(h, 0);
        }
        internal static ulong ReadToken(byte[] data, int at)
        {
            ulong v = 0;
            for (int i = 0; i < 8; i++) v |= (ulong)data[at + i] << (8 * i);
            return v;
        }
    }

    /// <summary>The side that joins: one Join, repeated byte for byte until there is an answer.</summary>
    internal sealed class NetJoining : NetHandshake
    {
        internal ulong Token;
        internal byte[] Join;
        private byte[] cancel;
        private readonly long until = Native.Ticks() + 15 * NetTransport.Second;
        private static readonly List<NetJoining> all = new List<NetJoining>();

        /// <summary>Null if the system gives no random numbers or the host's key is not one.</summary>
        internal static NetJoining Create(uint session, byte[] sessionKey, byte[] room)
        {
            NetJoining j = new NetJoining();
            j.secret = NetCrypto.Random(NetCrypto.KeySize);
            j.cancel = NetCrypto.Random(16);
            if (j.secret == null || j.cancel == null) return null;
            j.Session = session;
            j.SessionKey = sessionKey;
            j.room = NetCrypto.Copy(room);
            j.Token = TokenOf(j.cancel, 0);
            j.shared = new byte[NetCrypto.KeySize];
            if (NativeCrypto.Exchange(j.shared, j.secret, sessionKey, 0) == 0) { j.Wipe(); return null; }
            all.Add(j);
            return j;
        }

        internal void Write(byte[] text)
        {
            byte[] mine = new byte[NetCrypto.KeySize];
            NativeCrypto.PublicKey(mine, secret);
            PacketWriter w = NetTransport.Begin(NetPacketType.Join, Session);
            w.Write(Token);
            w.Write(mine);
            w.Write(text);
            w.Write(new byte[JoinText - text.Length + 2 * 16]);      // all of one size, or it would tell how long the names are
            Join = w.ToArray();
            DeriveJoinKeys(Join);
            NativeCrypto.Seal(Join, JoinTextAt, JoinProofAt, joinKey, 0);
            Array.Copy(Proof(Join), 0, Join, JoinProofAt, 16);
        }

        internal bool IsRefusal(NetPacket p) { return p.Length == KeyAt + 16 && NativeCrypto.Equal16(RefusalProof(Join), 0, p.Data, KeyAt) != 0; }

        /// <summary>Null, or the keys, and the packet's reader stands at the text.</summary>
        internal NetKeys Open(NetPacket p)
        {
            if (secret == null || p.Length < AcceptTextAt + 16) return null;
            if (NativeCrypto.Equal16(Check(Join, p.Data), 0, p.Data, AcceptCheckAt) == 0) return null;
            byte[] fresh = new byte[NetCrypto.KeySize];
            if (NativeCrypto.Exchange(fresh, secret, p.Data, KeyAt) == 0) return null;
            NetKeys keys = DeriveKeys(fresh, Join, p.Data, false);
            NativeCrypto.Wipe(fresh);
            if (keys.OpenAccept(p)) return keys;
            keys.Wipe();
            return null;
        }

        internal byte[] Cancel()
        {
            PacketWriter w = NetTransport.Begin(NetPacketType.Cancel, Session);
            w.Write(Token);
            w.Write(cancel);
            w.Write(CancelProof(w.ToArray()));
            return w.ToArray();
        }

        internal override void Wipe() { base.Wipe(); NativeCrypto.Wipe(cancel); all.Remove(this); }
        /// <summary>Those that the game has given up without asking for the result again.</summary>
        internal static void WipeOld(long now) { for (int i = all.Count - 1; i >= 0; i--) if (now > all[i].until) all[i].Wipe(); }
    }

    /// <summary>The host's side, for as long as its session lasts.</summary>
    internal sealed class NetHosting : NetHandshake
    {
        // base.room is the key that the Join at hand has proven, one of these two
        internal byte[] Room { get; private set; }
        internal byte[] Invite;
        /// <summary>Whether the Join at hand came from somebody invited, who may take a private slot.</summary>
        internal bool Invited { get { return room != NetCrypto.NoKey; } }

        /// <summary>Null if the system gives no random numbers.</summary>
        internal static NetHosting Create(byte[] room)
        {
            NetHosting h = new NetHosting();
            byte[] id = NetCrypto.Random(4);
            if (id == null || (h.secret = NetCrypto.Random(NetCrypto.KeySize)) == null || (h.Invite = NetCrypto.Random(NetCrypto.KeySize)) == null) return null;
            h.Session = NetTransport.ToId(id);
            h.room = h.Room = NetCrypto.Copy(room);
            NativeCrypto.PublicKey(h.SessionKey, h.secret);
            return h;
        }

        /// <summary>Whether this Join proves the room key or the invite secret. What follows for this Join uses the same one.</summary>
        internal bool IsProven(NetPacket p)
        {
            if (p.Length != JoinSize) return false;
            room = Invite;
            if (NativeCrypto.Equal16(Proof(p.Data), 0, p.Data, JoinProofAt) != 0) return true;
            room = Room;
            return NativeCrypto.Equal16(Proof(p.Data), 0, p.Data, JoinProofAt) != 0;
        }

        internal byte[] Refusal(NetPacket p) { return RefusalProof(p.Data); }
        /// <summary>Whether the sender of this Cancel made the Join with its token, and knows the room key or the invite secret.</summary>
        internal bool IsCancel(NetPacket p)
        {
            if (p.Length != KeyAt + 32) return false;
            room = Invite;
            bool proven = NativeCrypto.Equal16(CancelProof(p.Data), 0, p.Data, KeyAt + 16) != 0;
            room = Room;
            return (proven || NativeCrypto.Equal16(CancelProof(p.Data), 0, p.Data, KeyAt + 16) != 0) &&
                TokenOf(p.Data, KeyAt) == ReadToken(p.Data, TokenAt);
        }

        internal override void Wipe() { room = Room; base.Wipe(); NativeCrypto.Wipe(Invite); }

        /// <summary>The expensive part, 1 of 3. Null, or the Join as it came; the packet's reader stands at the text.</summary>
        internal byte[] Open(NetPacket p)
        {
            byte[] join = new byte[JoinSize];
            Array.Copy(p.Data, join, JoinSize);
            shared = new byte[NetCrypto.KeySize];
            if (NativeCrypto.Exchange(shared, secret, join, KeyAt) == 0) return null;
            DeriveJoinKeys(join);
            if (NativeCrypto.Open(p.Data, JoinTextAt, JoinProofAt, joinKey, 0) == 0) { WipeJoin(); return null; }
            p.Load(JoinTextAt, JoinTextAt + JoinText);
            return join;
        }

        /// <summary>The expensive part, 2 and 3 of 3: a fresh key for this connection only.
        /// Wipes `mine`, which is 32 random bytes and the secret half of H.</summary>
        internal NetKeys Accept(byte[] join, byte[] text, byte[] mine, out byte[] accept)
        {
            byte[] key = new byte[NetCrypto.KeySize], fresh = new byte[NetCrypto.KeySize];
            NativeCrypto.PublicKey(key, mine);
            PacketWriter w = NetTransport.Begin(NetPacketType.Accept, Session);
            w.Write(ReadToken(join, TokenAt));
            w.Write(key);
            w.Write(new byte[16]);
            w.Write(text);
            w.Write(new byte[127 - (text.Length + 127) % 128 + 16]);      // multiples of 128: tells less about the names
            accept = w.ToArray();
            Array.Copy(Check(join, accept), 0, accept, AcceptCheckAt, 16);
            NativeCrypto.Exchange(fresh, mine, join, KeyAt);      // Open has refused the keys for which this is always 0
            NetKeys keys = DeriveKeys(fresh, join, accept, true);
            keys.SealAccept(accept);
            NativeCrypto.Wipe(mine);
            NativeCrypto.Wipe(fresh);
            return keys;
        }
    }
}
