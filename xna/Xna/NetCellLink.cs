// The two files that this program shares with CellLink, in the title folder. CellLink's
// docs/designs/game-files.md is the contract.
//
//   celllink_status.txt   written here: what the player is doing, and on a host what a friend needs to join
//   celllink_join.txt     read here: a ticket into a friend's session. It becomes XNA's InviteAccepted, and
//                         the game's own invitation code then calls BeginJoinInvited.
//
// The files are read and written by a thread of xna/native/xna_celllink.c, because a busy hard disk can
// take longer than a frame. That thread deletes a ticket before it hands it over, so no ticket can bring
// the program back to the same failure after a restart.
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework.GamerServices;

namespace Microsoft.Xna.Framework.Net
{
    /// <summary>A ticket file. Anybody who can write to the disk can write one, so nothing in it is believed
    /// before the whole file has been checked.</summary>
    internal sealed class NetTicket
    {
        internal const int MaxSize = 2048;
        internal ulong Id;
        internal string Protocol;
        internal uint Session;
        internal readonly byte[] HostKey = new byte[NetCrypto.KeySize], Invite = new byte[NetCrypto.KeySize];
        internal uint Ip;
        internal int Port;
        internal string From;
        internal string Relay;          // null: the host is reached directly. Not checked here: see UseRelay
        /// <summary>240.0.0.1:3174 stands for the host behind a relay. It is never an address on a network.</summary>
        internal const uint RelayedHost = 0xF0000001;
        internal const int RelayedPort = 3174;

        private const int HasId = 1, HasProtocol = 2, HasSession = 4, HasHostKey = 8, HasInvite = 16, HasAddress = 32, HasFrom = 64, HasAll = 127, HasRelay = 128;

        /// <summary>Null if the file is not a ticket, and then why.</summary>
        internal static NetTicket Read(byte[] d, int length, out string problem)
        {
            problem = "larger than " + MaxSize.ToString() + " bytes";
            if (length > MaxSize) return null;
            problem = "not plain text";
            for (int i = 0; i < length; i++) if (d[i] != '\n' && (d[i] < ' ' || d[i] > '~')) return null;

            int end = EndOfLine(d, 0, length), has = 0;
            problem = "another first line";
            if (!Is(d, 0, end, "CELLLINK-JOIN 1")) return null;
            NetTicket t = new NetTicket();
            for (int start = end + 1; start < length; start = end + 1)
            {
                end = EndOfLine(d, start, length);
                int at = Find(d, start, end, '=');
                problem = "a line without a name";
                if (at <= start) { t.Wipe(); return null; }
                int field = 0;
                bool good = true;
                int v = at + 1;
                if (Is(d, start, at, "id")) { field = HasId; good = v + 16 == end && Hex(d, v, 16, out t.Id); }
                else if (Is(d, start, at, "protocol")) { field = HasProtocol; good = IsName(d, v, end, 8); t.Protocol = Text(d, v, end); }
                else if (Is(d, start, at, "session")) { field = HasSession; ulong s = 0; good = v + 8 == end && Hex(d, v, 8, out s); t.Session = (uint)s; }
                else if (Is(d, start, at, "hostkey")) { field = HasHostKey; good = Hex(d, v, end, t.HostKey); }
                else if (Is(d, start, at, "invite")) { field = HasInvite; good = Hex(d, v, end, t.Invite); }
                else if (Is(d, start, at, "address")) { field = HasAddress; good = Address(d, v, end, out t.Ip, out t.Port); }
                else if (Is(d, start, at, "from")) { field = HasFrom; good = IsName(d, v, end, 20); t.From = Text(d, v, end); }
                else if (Is(d, start, at, "relay")) { field = HasRelay; good = end > v; t.Relay = Text(d, v, end); }
                problem = (good ? "twice " : "bad ") + Text(d, start, Math.Min(at, start + 16));
                if (!good || (has & field) != 0) { t.Wipe(); return null; }
                has |= field;
            }
            problem = "something is missing";
            if ((has & HasAll) != HasAll) { t.Wipe(); return null; }
            problem = "an address that does not fit";
            if (t.Relay != null ? t.Ip != RelayedHost || t.Port != RelayedPort : t.Ip >> 24 >= 224) { t.Wipe(); return null; }
            return t;
        }

        private static int EndOfLine(byte[] d, int start, int length)
        {
            int at = Find(d, start, length, '\n');
            return at < 0 ? length : at;
        }
        private static int Find(byte[] d, int start, int end, char c)
        {
            for (int i = start; i < end; i++) if (d[i] == c) return i;
            return -1;
        }
        private static bool Is(byte[] d, int start, int end, string text)
        {
            if (end - start != text.Length) return false;
            for (int i = 0; i < text.Length; i++) if (d[start + i] != text[i]) return false;
            return true;
        }
        private static string Text(byte[] d, int start, int end)
        {
            char[] s = new char[end - start];
            for (int i = 0; i < s.Length; i++) s[i] = (char)d[start + i];
            return new string(s);
        }
        /// <summary>1 to max of the characters that a player's name can have.</summary>
        private static bool IsName(byte[] d, int start, int end, int max)
        {
            if (end <= start || end - start > max) return false;
            for (int i = start; i < end; i++)
                if (!((d[i] >= '0' && d[i] <= '9') || (d[i] >= 'A' && d[i] <= 'Z') || (d[i] >= 'a' && d[i] <= 'z') || d[i] == '_' || d[i] == ' ')) return false;
            return true;
        }
        private static int Digit(byte c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
        }
        private static bool Hex(byte[] d, int start, int digits, out ulong v)
        {
            v = 0;
            for (int i = 0; i < digits; i++)
            {
                int h = Digit(d[start + i]);
                if (h < 0) return false;
                v = (v << 4) | (uint)h;
            }
            return true;
        }
        /// <summary>As many bytes as the array has. All zero is no key: it would stand for an open game.</summary>
        private static bool Hex(byte[] d, int start, int end, byte[] value)
        {
            if (end - start != 2 * value.Length) return false;
            int any = 0;
            for (int i = 0; i < value.Length; i++)
            {
                int high = Digit(d[start + 2 * i]), low = Digit(d[start + 2 * i + 1]);
                if (high < 0 || low < 0) return false;
                value[i] = (byte)(high << 4 | low);
                any |= value[i];
            }
            return any != 0;
        }
        private static bool Number(byte[] d, int start, int end, int max, out int v)
        {
            v = 0;
            if (end <= start || end - start > 5 || (d[start] == '0' && end - start > 1)) return false;
            for (int i = start; i < end; i++)
            {
                if (d[i] < '0' || d[i] > '9') return false;
                v = 10 * v + d[i] - '0';
            }
            return v <= max;
        }
        /// <summary>a.b.c.d:port. Read refuses what is not one machine.</summary>
        private static bool Address(byte[] d, int start, int end, out uint ip, out int port)
        {
            ip = 0;
            port = 0;
            for (int i = 0; i < 4; i++)
            {
                int to = Find(d, start, end, i < 3 ? '.' : ':'), part;
                if (to < 0 || !Number(d, start, to, 255, out part)) return false;
                ip = (ip << 8) | (uint)part;
                start = to + 1;
            }
            return ip >> 24 != 0 && Number(d, start, end, 65535, out port) && port > 0;
        }

        internal void Wipe()
        {
            NativeCrypto.Wipe(Invite);
            Relay = null;
        }
    }

    /// <summary>ASCII text in a buffer that never grows: what does not fit is left out.</summary>
    internal sealed class NetStatusText
    {
        internal readonly byte[] Data = new byte[NetTicket.MaxSize];
        internal int Length;
        internal bool HasRoomForPlayer { get { return Length < NetTicket.MaxSize - 64; } }
        private void Put(char c) { if (Length < Data.Length) Data[Length++] = (byte)c; }
        internal NetStatusText Add(string s) { for (int i = 0; i < s.Length; i++) Put(s[i]); return this; }
        internal NetStatusText Add(long v) { return Add(v.ToString()); }
        internal NetStatusText Line(string name) { return Add(name).Add("="); }
        internal void End() { Put('\n'); }
        internal NetStatusText Hex(byte[] b)
        {
            for (int i = 0; i < b.Length; i++) { Put("0123456789abcdef"[b[i] >> 4]); Put("0123456789abcdef"[b[i] & 15]); }
            return this;
        }
        internal NetStatusText Hex(uint v)
        {
            for (int i = 28; i >= 0; i -= 4) Put("0123456789abcdef"[(int)(v >> i) & 15]);
            return this;
        }
        internal NetStatusText Address(uint ip)
        {
            return Add(ip >> 24).Add(".").Add((ip >> 16) & 255).Add(".").Add((ip >> 8) & 255).Add(".").Add(ip & 255);
        }
        internal NetStatusText Add(NetStatusText t)
        {
            for (int i = 0; i < t.Length; i++) Put((char)t.Data[i]);
            return this;
        }
        internal bool Same(NetStatusText t)
        {
            if (Length != t.Length) return false;
            for (int i = 0; i < Length; i++) if (Data[i] != t.Data[i]) return false;
            return true;
        }
        /// <summary>Empty, and no secret is left in the buffer.</summary>
        internal void Clear() { NativeCrypto.Wipe(Data); Length = 0; }
    }

    internal sealed class NetCellLink
    {
        internal static NetCellLink Current = new NetCellLink();      // of this program; the tests have several

        private const long LookEvery = NetTransport.Second, WriteEvery = 10 * NetTransport.Second, AskEvery = 250 * NetTransport.Millisecond;
        private const long InvitationLasts = 600 * NetTransport.Second;
        private const int Remembered = 64;
        private readonly byte[] file = new byte[NetTicket.MaxSize + 1];
        private readonly ulong[] taken = new ulong[Remembered];
        private int takenCount;
        private readonly uint[] hosted = new uint[Remembered];      // sessions of this run; CellLink can send their tickets late
        private int hostedCount;
        private NetTicket waiting;      // until the game listens
        private NetTicket invited;      // after InviteAccepted, until the game joins; it may ask the player first

        private byte[] run;             // null: no random numbers, so no status file
        private NetStatusText body = new NetStatusText(), written = new NetStatusText();
        private readonly NetStatusText whole = new NetStatusText();
        private bool begun, closed;
        private int problems;
        private long invitedAt, started, looked, wrote, asked, beat;

        /// <summary>Once in each step of the game. Nothing that goes wrong with the files may end the game.</summary>
        internal void Update()
        {
            if (closed) return;
            try
            {
                long now = Native.Ticks();
                if (!begun)
                {
                    begun = true;
                    started = now;
                    run = NetCrypto.Random(8);
                }
                if (asked == 0 || now - asked >= AskEvery) { asked = now; AskForTicket(); }
                if (waiting != null) Invite();
                if (invited != null && now - invitedAt > InvitationLasts) { invited.Wipe(); invited = null; }      // the player said no
                if (run != null && (looked == 0 || now - looked >= LookEvery)) { looked = now; WriteStatus(now); }
            }
            catch (Exception e) { if (++problems <= 5) Native.Log("celllink: " + e.Message); }
        }

        // ---- the ticket

        private void AskForTicket()
        {
            int size = Native.CellLinkTicket(file);
            if (size == 0) return;
            if (size == -1) { Native.Log("celllink: a ticket cannot be deleted, so it is not used"); return; }
            if (size < 0) { Native.Log("celllink: the status file cannot be written"); return; }
            string problem;
            NetTicket t = NetTicket.Read(file, size, out problem);
            NativeCrypto.Wipe(file);
            if (t == null) { Native.Log("celllink: ignored a ticket: " + problem); return; }
            for (int i = 0; i < Remembered && i < takenCount; i++)
                if (taken[i] == t.Id) { Native.Log("celllink: ignored a ticket that was used before"); t.Wipe(); return; }
            taken[takenCount++ % Remembered] = t.Id;
            NetworkSession live = NetworkSession.Live;
            bool own = live != null && live.Id == t.Session;
            for (int i = 0; i < Remembered && i < hostedCount; i++) own |= hosted[i] == t.Session;
            if (own) { ForThisSession(live, t); return; }
            if (waiting != null) waiting.Wipe();
            waiting = t;
        }

        /// <summary>A ticket of a session that this program is in, or has hosted, joins nothing. The host gets one to open
        /// its session to friends behind a relay.</summary>
        private static void ForThisSession(NetworkSession live, NetTicket t)
        {
            if (live == null || live.Id != t.Session || !live.IsHost || t.Relay == null) Native.Log("celllink: ignored a ticket into the session of this program");
            else if (!UseRelay(t.Relay, t.Session)) Native.Log("celllink: the relay for this session cannot be used");
            t.Wipe();
        }

        /// <summary>Sends the session's packets through a relay from now on; false if the value is malformed.</summary>
        private static bool UseRelay(string value, uint session)
        {
            return false;      // the relay is not part of this version yet
        }

        private void Invite()
        {
            if (Gamer.SignedInGamers.Count == 0) return;
            if (!NetworkSession.AcceptsInvitations) return;
            // all of it before the event: the game could join, or fail, inside
            if (invited != null) invited.Wipe();
            invited = waiting;
            invitedAt = Native.Ticks();
            waiting = null;
            Native.Log("celllink: invited to the session of " + invited.From);
            NetworkSession.RaiseInviteAccepted(Gamer.SignedInGamers[0]);
        }

        /// <summary>For BeginJoinInvited: the session of the last InviteAccepted, once; null if there is none
        /// or it cannot be joined. Its key is the ticket's: whatever answers must have the secret half.</summary>
        internal AvailableNetworkSession TakeInvited(List<SignedInGamer> gamers)
        {
            NetTicket t = invited;
            invited = null;
            if (t == null) { Native.Log("celllink: no invitation to join"); return null; }
            if (t.Protocol != NetTransport.Protocol)
            {
                Native.Log("celllink: " + t.From + " has another version of the game (" + t.Protocol + ", here " + NetTransport.Protocol + ")");
                t.Wipe();
                return null;
            }
            if (t.Relay != null && !UseRelay(t.Relay, t.Session))
            {
                Native.Log("celllink: the relay to " + t.From + " cannot be used");
                t.Wipe();
                return null;
            }
            AvailableNetworkSession s = new AvailableNetworkSession();
            s.Ip = t.Ip;
            s.Port = t.Port;
            s.SessionId = t.Session;
            s.SessionKey = t.HostKey;
            s.Room = t.Invite;
            s.Properties = new NetworkSessionProperties();
            s.Joining = gamers;
            return s;
        }

        // ---- the status

        private void Head(NetStatusText t, long now)
        {
            t.Clear();
            t.Add("CELLLINK-STATUS 1").End();
            t.Line("protocol").Add(NetTransport.Protocol).End();
            t.Line("run").Hex(run).End();
            t.Line("beat").Add(++beat).End();
            t.Line("up").Add((now - started) / NetTransport.Second).End();
        }

        private void WriteStatus(long now)
        {
            NetworkSession live = NetworkSession.Live;
            bool playing = live != null ? live.SessionState == NetworkSessionState.Playing : PlaysAlone();
            body.Clear();
            body.Line("state").Add(playing ? "playing" : live != null ? "lobby" : "menu").End();
            if (live != null) live.Describe(body);
            if (live != null && live.IsHost && (hostedCount == 0 || hosted[(hostedCount - 1) % Remembered] != live.Id)) hosted[hostedCount++ % Remembered] = live.Id;
            if (wrote != 0 && now - wrote < WriteEvery && body.Same(written)) return;
            wrote = now;
            Head(whole, now);
            whole.Add(body);
            Native.CellLinkStatus(whole.Data, whole.Length);
            whole.Clear();
            NetStatusText t = written;
            written = body;
            body = t;
        }
        /// <summary>Outside a session only the game knows, and it tells the player's presence.</summary>
        private static bool PlaysAlone()
        {
            if (Gamer.SignedInGamers.Count == 0) return false;
            string mode = Gamer.SignedInGamers[0].Presence.modeString;
            return mode == "Questing" || mode == "QuestingLive";
        }

        /// <summary>The program ends. Waits a moment for the disk, then the file says so and has no secrets.</summary>
        internal void Close()
        {
            if (closed) return;
            closed = true;
            if (waiting != null) waiting.Wipe();
            if (invited != null) invited.Wipe();
            waiting = invited = null;
            body.Clear();
            written.Clear();
            if (run == null) return;
            Head(whole, Native.Ticks());
            whole.Line("state").Add("closed").End();
            Native.CellLinkClose(whole.Data, whole.Length);
        }
    }
}
