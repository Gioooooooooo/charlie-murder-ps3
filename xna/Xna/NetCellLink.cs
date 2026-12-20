// The two files that this program shares with CellLink, in the title folder. CellLink's
// docs/designs/game-files.md is the contract.
//
//   celllink_status.txt   written here: what the player is doing, and on a host what a friend needs to join
//   celllink_join.txt     read here: a ticket into a friend's session. It becomes XNA's InviteAccepted, and
//                         the game's own invitation code then calls BeginJoinInvited.
//   celllink_search.txt   written here while Quick Match searches: CellLink picks an open game on its server
//   celllink_found.txt    read here: CellLink's answer. With result=joining it has written a ticket, which the
//                         search takes (no invitation): the game's Quick Match joins that session.
// CellLink's docs/designs/quick-match.md is the contract for the last two.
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

        internal static int EndOfLine(byte[] d, int start, int length)
        {
            int at = Find(d, start, length, '\n');
            return at < 0 ? length : at;
        }
        internal static int Find(byte[] d, int start, int end, char c)
        {
            for (int i = start; i < end; i++) if (d[i] == c) return i;
            return -1;
        }
        internal static bool Is(byte[] d, int start, int end, string text)
        {
            if (end - start != text.Length) return false;
            for (int i = 0; i < text.Length; i++) if (d[start + i] != text[i]) return false;
            return true;
        }
        internal static string Text(byte[] d, int start, int end)
        {
            char[] s = new char[end - start];
            for (int i = 0; i < s.Length; i++) s[i] = (char)d[start + i];
            return new string(s);
        }
        /// <summary>1 to max of the characters that a player's name can have.</summary>
        internal static bool IsName(byte[] d, int start, int end, int max)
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
        internal static bool Hex(byte[] d, int start, int digits, out ulong v)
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
        /// <summary>1 to max decimal digits.</summary>
        internal static bool Digits(byte[] d, int start, int end, int max)
        {
            if (end <= start || end - start > max) return false;
            for (int i = start; i < end; i++) if (d[i] < '0' || d[i] > '9') return false;
            return true;
        }
        internal static bool Number(byte[] d, int start, int end, int max, out int v)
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

    /// <summary>CellLink's answer to a search. Anybody who can write to the disk can write one: nothing in it is used
    /// before the whole file has been checked.</summary>
    internal sealed class NetFound
    {
        internal const int MaxSize = 4096;
        internal string Result;         // games, none, joining or error
        internal string Message = "";   // for the player; logged
        internal ulong Ticket;          // with joining: the id of the ticket that CellLink wrote
        internal int Games;
        internal int Ping;              // of the first game: milliseconds, 0 if unknown
        internal string Host;           // of the first game

        /// <summary>Null if the file is not the answer to the search `id`, and then why.</summary>
        internal static NetFound Read(byte[] d, int length, ulong id, out string problem)
        {
            problem = "larger than " + MaxSize.ToString() + " bytes";
            if (length > MaxSize) return null;
            problem = "not plain text";
            for (int i = 0; i < length; i++) if (d[i] != '\n' && (d[i] < ' ' || d[i] > '~')) return null;
            int end = NetTicket.EndOfLine(d, 0, length);
            problem = "another first line";
            if (!NetTicket.Is(d, 0, end, "CELLLINK-FOUND 1")) return null;
            NetFound f = new NetFound();
            const int HasId = 1, HasKind = 2, HasResult = 4, HasMessage = 8, HasTicket = 16;
            int has = 0;
            ulong answers = 0;
            for (int start = end + 1; start < length; start = end + 1)
            {
                end = NetTicket.EndOfLine(d, start, length);
                int at = NetTicket.Find(d, start, end, '=');
                problem = "a line without a name";
                if (at <= start) return null;
                int v = at + 1, field = 0;
                bool good = true;
                if (NetTicket.Is(d, start, at, "id")) { field = HasId; good = v + 16 == end && NetTicket.Hex(d, v, 16, out answers); }
                else if (NetTicket.Is(d, start, at, "kind")) { field = HasKind; good = NetTicket.Is(d, v, end, "quick") || NetTicket.Is(d, v, end, "list") || NetTicket.Is(d, v, end, "join"); }
                else if (NetTicket.Is(d, start, at, "result"))
                {
                    field = HasResult;
                    f.Result = NetTicket.Text(d, v, end);
                    good = f.Result == "games" || f.Result == "none" || f.Result == "joining" || f.Result == "error";
                }
                else if (NetTicket.Is(d, start, at, "message")) { field = HasMessage; good = end - v <= 120; f.Message = NetTicket.Text(d, v, end); }
                else if (NetTicket.Is(d, start, at, "ticket")) { field = HasTicket; good = v + 16 == end && NetTicket.Hex(d, v, 16, out f.Ticket); }
                else if (NetTicket.Is(d, start, at, "game")) good = f.Game(d, v, end);
                problem = (good ? "twice " : "bad ") + NetTicket.Text(d, start, Math.Min(at, start + 16));
                if (!good || (has & field) != 0) return null;
                has |= field;
            }
            problem = "something is missing";
            if ((has & (HasId | HasResult)) != (HasId | HasResult)) return null;
            if (f.Result == "joining" && ((has & HasTicket) == 0 || f.Ticket == 0)) return null;
            problem = "the answer to another search";
            if (answers != id) return null;
            return f;
        }

        /// <summary>pick,players,max,state,ping,uid,host: only the first game's ping and host are kept.</summary>
        private bool Game(byte[] d, int start, int end)
        {
            int[] at = new int[7];
            int n = 0;
            at[n++] = start;
            for (int i = start; i < end && n < 7; i++) if (d[i] == ',') at[n++] = i + 1;
            if (n < 7) return false;
            ulong pick;
            int players, max, ping = 0;
            if (at[1] - 1 - at[0] != 8 || !NetTicket.Hex(d, at[0], 8, out pick)) return false;
            if (!NetTicket.Number(d, at[1], at[2] - 1, 99, out players) || !NetTicket.Number(d, at[2], at[3] - 1, 99, out max)) return false;
            if (!NetTicket.Is(d, at[3], at[4] - 1, "lobby") && !NetTicket.Is(d, at[3], at[4] - 1, "playing")) return false;
            if (!NetTicket.Is(d, at[4], at[5] - 1, "-") && (!NetTicket.Number(d, at[4], at[5] - 1, 9999, out ping) || ping == 0)) return false;
            if (!NetTicket.Digits(d, at[5], at[6] - 1, 20)) return false;
            if (!NetTicket.IsName(d, at[6], end, 20)) return false;
            if (Games++ == 0) { Ping = ping; Host = NetTicket.Text(d, at[6], end); }
            return true;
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

        // Quick Match through CellLink's server
        internal const long AnswerWithin = 7 * NetTransport.Second;      // CellLink reads every 5 s; then the FTP
        internal const long AnswerWithinWhenSilent = 3 * NetTransport.Second;
        internal const long TicketWithin = 4 * NetTransport.Second;      // after the answer; the ticket is written first
        private const long SearchLasts = 20 * NetTransport.Second;      // a search that the game never finished
        internal const string TitleId = "58410b83";      // the game's on the Xbox
        private bool silent;            // the last search got no answer in time
        private ulong searchId, searchTicket;
        private long searchAt;
        private NetTicket held;         // a ticket that came during a search: it may be the search's
        private readonly ulong[] unused = new ulong[4];      // tickets of searches that were not used: they invite nobody
        private int unusedCount;
        private byte[] found;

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
                if (searchId != 0 && now - searchAt > SearchLasts) EndSearch(searchId, true);
                if (waiting != null && searchId == 0) Invite();      // Quick Match first: its answer can name a ticket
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
            silent = false;
            for (int i = 0; i < unused.Length && i < unusedCount; i++)
                if (unused[i] == t.Id) { Native.Log("celllink: dropped the ticket of an earlier Quick Match"); t.Wipe(); return; }
            NetworkSession live = NetworkSession.Live;
            bool own = live != null && live.Id == t.Session;
            for (int i = 0; i < Remembered && i < hostedCount; i++) own |= hosted[i] == t.Session;
            if (own) { ForThisSession(live, t); return; }
            if (searchId != 0)
            {
                // Quick Match may be waiting for this one: CellLink writes the ticket before its answer
                if (held != null) Release();
                held = t;
                return;
            }
            if (waiting != null) waiting.Wipe();
            waiting = t;
        }

        /// <summary>A ticket that was held during a search, but is not the search's: an invitation as usual.</summary>
        private void Release()
        {
            if (waiting != null) waiting.Wipe();
            waiting = held;
            held = null;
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
            return NetRelay.Use(value, session);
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
            AvailableNetworkSession s = SessionOf(t, gamers);
            if (s == null) return null;
            if (t.Relay != null && !UseRelay(t.Relay, t.Session))
            {
                Native.Log("celllink: the relay to " + t.From + " cannot be used");
                t.Wipe();
                return null;
            }
            s.Room = t.Invite;
            return s;
        }

        /// <summary>The session of a ticket, or null if it is of another version (and then the ticket is wiped). Room is
        /// left to the caller.</summary>
        private static AvailableNetworkSession SessionOf(NetTicket t, List<SignedInGamer> gamers)
        {
            if (t.Protocol != NetTransport.Protocol)
            {
                Native.Log("celllink: " + t.From + " has another version of the game (" + t.Protocol + ", here " + NetTransport.Protocol + ")");
                t.Wipe();
                return null;
            }
            AvailableNetworkSession s = new AvailableNetworkSession();
            s.Ip = t.Ip;
            s.Port = t.Port;
            s.SessionId = t.Session;
            s.SessionKey = t.HostKey;
            s.Properties = new NetworkSessionProperties();
            s.Joining = gamers;
            return s;
        }

        // ---- Quick Match: CellLink picks an open game on its server

        /// <summary>Asks CellLink for a game, for `players` players of this console; 0 if it is not asked: this console is
        /// not one of CellLink's, or there are no files. A search that is still going on is forgotten.</summary>
        internal ulong BeginSearch(int players)
        {
            if (closed || !begun || run == null || Native.CellLinkManaged() == 0) return 0;
            byte[] r = NetCrypto.Random(8);
            if (r == null) return 0;
            if (searchId != 0) EndSearch(searchId, true);
            ulong id = 0;
            for (int i = 0; i < 8; i++) id = id << 8 | r[i];
            searchId = id | 1;
            searchTicket = 0;
            searchAt = Native.Ticks();
            NetStatusText t = new NetStatusText();
            t.Add("CELLLINK-SEARCH 1").End();
            t.Line("id").Hex((uint)(searchId >> 32)).Hex((uint)searchId).End();
            t.Line("kind").Add("quick").End();
            t.Line("max").Add(Math.Max(1, Math.Min(players, 8))).End();
            t.Line("title").Add(TitleId).End();
            Native.CellLinkSearch(t.Data, t.Length);
            return searchId;
        }

        /// <summary>How long a search waits for CellLink's answer.</summary>
        internal long AnswerWait { get { return silent ? AnswerWithinWhenSilent : AnswerWithin; } }

        /// <summary>CellLink's answer to the search `id`, once; null while there is none.</summary>
        internal NetFound TakeAnswer(ulong id)
        {
            if (id == 0 || id != searchId || closed) return null;
            try
            {
                if (found == null) found = new byte[NetFound.MaxSize + 1];
                int size = Native.CellLinkFound(found);
                if (size <= 0) return null;
                string problem;
                NetFound f = NetFound.Read(found, size, id, out problem);
                NativeCrypto.Wipe(found);
                if (f == null) { Native.Log("celllink: ignored an answer to a search: " + problem); return null; }
                silent = false;
                Native.Log("celllink: Quick Match: " + f.Result + (f.Host != null ? ", " + f.Host : "") + (f.Message != "" ? ": " + f.Message : ""));
                if (f.Result == "joining") searchTicket = f.Ticket;
                return f;
            }
            catch (Exception e) { if (++problems <= 5) Native.Log("celllink: " + e.Message); return null; }
        }

        /// <summary>The session of the ticket that CellLink wrote for the search, once it is here; null until then, or if it
        /// cannot be joined. Its key is the ticket's, and Room the invite secret; Relay is entered by BeginJoin.</summary>
        internal AvailableNetworkSession TakeSearchTicket(ulong id, List<SignedInGamer> gamers)
        {
            if (id == 0 || id != searchId || searchTicket == 0 || held == null || held.Id != searchTicket) return null;
            NetTicket t = held;
            held = null;
            searchTicket = 0;
            AvailableNetworkSession s = SessionOf(t, gamers);
            if (s == null) return null;
            s.Room = t.Invite;
            s.Relay = t.Relay;
            s.FromCellLink = true;
            Native.Log("celllink: Quick Match: the session of " + t.From);
            return s;
        }

        /// <summary>The search is over: its file goes. A ticket that CellLink writes for it later invites nobody; others that
        /// came meanwhile are invitations as usual. Without an answer in time the next search waits less.</summary>
        internal void EndSearch(ulong id, bool answered)
        {
            if (id == 0 || id != searchId) return;
            searchId = 0;
            if (searchTicket != 0) unused[unusedCount++ % unused.Length] = searchTicket;
            searchTicket = 0;
            if (held != null) Release();
            if (!answered) silent = true;
            if (!closed) Native.CellLinkSearch(null, 0);
        }

        // ---- the status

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
            if (held != null) held.Wipe();
            waiting = invited = held = null;
            body.Clear();
            written.Clear();
            if (run == null) return;
            Head(whole, Native.Ticks());
            whole.Line("state").Add("closed").End();
            Native.CellLinkClose(whole.Data, whole.Length);
        }
    }
}
