// NetworkSession over UDP on the local network. The host owns the player list; clients only talk to
// the host, which passes game data on to the other clients. As in XNA, sessions change and raise
// their events only inside Update(), and the asynchronous calls make progress when IsCompleted is
// read. An invitation is a ticket from CellLink (NetCellLink.cs).
using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Xna.Framework.GamerServices;

namespace Microsoft.Xna.Framework.Net
{
    /// <summary>An operation that advances each time the game asks whether it is finished.</summary>
    internal abstract class NetworkOperation : IAsyncResult
    {
        private readonly AsyncCallback callback;
        private bool done;
        protected NetworkOperation(AsyncCallback callback) { this.callback = callback; }
        protected abstract bool Step();
        public bool IsCompleted
        {
            get
            {
                if (!done && Step())
                {
                    done = true;
                    if (callback != null) callback(this);
                }
                return done;
            }
        }
        internal void Finish() { while (!IsCompleted) Native.SleepMicroseconds(5000); }
    }

    internal sealed class CreateOperation : NetworkOperation
    {
        internal readonly NetworkSession Session;
        internal CreateOperation(NetworkSession session, AsyncCallback callback) : base(callback) { Session = session; }
        protected override bool Step() { return true; }
    }

    internal sealed class FindOperation : NetworkOperation
    {
        private const long RepeatEvery = 250 * NetTransport.Millisecond, GiveUpAfter = 1250 * NetTransport.Millisecond;
        private const long WaitForOther = 1000 * NetTransport.Millisecond, LongestWait = 8 * NetTransport.Second;
        private const int MaxFound = 32;
        internal readonly List<AvailableNetworkSession> Found = new List<AvailableNetworkSession>();
        internal readonly bool Online;
        private readonly NetworkSessionProperties search;
        private readonly List<SignedInGamer> gamers;
        private readonly uint id;
        private readonly byte[] room = NetCrypto.RoomKey();
        private readonly long[] sentAt = new long[256];      // by round
        private byte round;
        private readonly long started = Native.Ticks();
        private long lastSent, giveUp;
        private bool searched;           // on the network
        // CellLink's server: the sessions of everybody on it (NetCellLink.cs)
        private readonly NetCellLink cellLink;
        private readonly ulong askedCellLink;      // 0: not asked
        private long cellLinkUntil;
        private bool answered, cellLinkDone;
        internal int FromCellLink;

        internal FindOperation(NetworkSessionProperties search, List<SignedInGamer> gamers, AsyncCallback callback) : base(callback)
        {
            this.search = search;
            this.gamers = gamers;
            byte[] random = NetTransport.Open() ? NetCrypto.Random(4) : null;
            Online = random != null;
            if (Online) id = NetTransport.ToId(random);
            giveUp = started + GiveUpAfter;
            if (!Online) return;
            NetTransport.BeginPoll();
            while (NetTransport.Receive() != null) { }      // whatever arrived while nobody was listening
            cellLink = NetCellLink.Current;
            if (cellLink != null && (askedCellLink = cellLink.BeginSearch(gamers.Count)) != 0) cellLinkUntil = started + cellLink.AnswerWait;
        }

        protected override bool Step()
        {
            if (!Online) return true;
            long now = Native.Ticks();
            NetPacket p;
            NetTransport.BeginPoll();
            while ((p = NetTransport.Receive()) != null)
            {
                try
                {
                    if (p.Type == NetPacketType.Found && p.Id == id) Add(p, now);
                    else if (p.Type == NetPacketType.Find && p.Id < id) WaitFor(p, now);
                }
                catch (Exception) { }
            }
            if (askedCellLink != 0 && !cellLinkDone) AskCellLink(now);
            if (!searched)
            {
                if (now > giveUp) searched = true;
                else if (lastSent == 0 || now - lastSent > RepeatEvery)
                {
                    // a second round in case a packet was lost, then whatever answered is enough
                    if (Found.Count > 0 && now - started > 2 * RepeatEvery) searched = true;
                    else
                    {
                        lastSent = now;
                        sentAt[++round] = now;
                        PacketWriter w = NetTransport.Begin(NetPacketType.Find, id);
                        w.Write(round);
                        search.Write(w);
                        NetCrypto.AddRoomTag(w, room);
                        NetTransport.Broadcast(w);
                    }
                }
            }
            if (!searched) return false;
            // CellLink picks among everybody on its server, also the sessions on this network, so it is waited for
            if (askedCellLink != 0 && !cellLinkDone && now <= cellLinkUntil) return false;
            if (askedCellLink != 0) cellLink.EndSearch(askedCellLink, answered);
            return true;
        }

        /// <summary>CellLink answers, and with "joining" it has written a ticket, which comes a moment later.</summary>
        private void AskCellLink(long now)
        {
            if (!answered)
            {
                NetFound f = cellLink.TakeAnswer(askedCellLink);
                if (f == null) return;
                answered = true;
                pingOfPick = f.Ping;
                if (f.Result != "joining") { cellLinkDone = true; return; }
                cellLinkUntil = now + NetCellLink.TicketWithin;
            }
            AvailableNetworkSession s = cellLink.TakeSearchTicket(askedCellLink, gamers);
            if (s == null) return;
            cellLinkDone = true;
            s.Properties = search;
            // the game takes the session with the shortest time; one on its own network answers in a few ms
            int ms = pingOfPick > 0 ? Math.Min(pingOfPick, 999) : s.Relay != null ? 150 : 60;
            s.Quality = new QualityOfService(new TimeSpan(ms * NetTransport.Millisecond));
            for (int k = 0; k < Found.Count; k++)
                if (Found[k].SessionId == s.SessionId) { NetCrypto.Wipe(s.Room); return; }      // heard on the network: directly
            if (Found.Count >= MaxFound) Found.RemoveAt(Found.Count - 1);
            Found.Add(s);
            FromCellLink++;
        }
        private int pingOfPick;

        /// <summary>
        /// Two machines search at the same time: if both gave up, both would host and wait for the other.
        /// The one with the higher number keeps searching until the other one has had time to host.
        /// </summary>
        private void WaitFor(NetPacket p, long now)
        {
            p.Reader.ReadByte();
            NetworkSessionProperties other = NetworkSessionProperties.Read(p.Reader);
            if (!NetCrypto.CheckRoomTag(p, room) || !other.Matches(search) || !search.Matches(other)) return;
            giveUp = Math.Min(Math.Max(giveUp, now + WaitForOther), started + LongestWait);
        }

        private void Add(NetPacket p, long now)
        {
            if (Found.Count >= MaxFound) return;
            AvailableNetworkSession s = new AvailableNetworkSession();
            s.Ip = p.Ip;
            s.Port = p.Port;
            long sent = sentAt[p.Reader.ReadByte()];
            s.SessionId = p.Reader.ReadUInt32();
            s.SessionKey = p.Reader.ReadBytes(NetCrypto.KeySize);
            s.Properties = NetworkSessionProperties.Read(p.Reader);
            s.Room = room;
            s.Joining = gamers;
            long roundtrip = now - sent;
            if (sent == 0 || !NetCrypto.CheckRoomTag(p, room) || roundtrip > GiveUpAfter) return;
            s.Quality = new QualityOfService(new TimeSpan(roundtrip));
            for (int i = 0; i < Found.Count; i++)
            {
                if (Found[i].SessionId != s.SessionId) continue;
                if (!Found[i].FromCellLink) return;
                // heard on the own network: directly, and with a time that was measured
                NetCrypto.Wipe(Found[i].Room);
                Found[i] = s;
                FromCellLink--;
                return;
            }
            Found.Add(s);
        }
    }

    internal sealed class JoinOperation : NetworkOperation
    {
        private const long RepeatEvery = 250 * NetTransport.Millisecond, GiveUpAfter = 6 * NetTransport.Second;
        internal NetworkSession Session;      // null once completed: the join failed
        private readonly AvailableNetworkSession target;
        private readonly NetJoining joining;
        private readonly long started = Native.Ticks();
        private const long RefusalWait = 600 * NetTransport.Millisecond;
        private long lastSent, refused;

        /// <summary>Without a target it fails at once.</summary>
        internal JoinOperation(AvailableNetworkSession target, AsyncCallback callback) : base(callback)
        {
            this.target = target;
            if (target == null || !NetTransport.Open() || (joining = NetJoining.Create(target.SessionId, target.SessionKey, target.Room)) == null) return;
            PacketWriter w = new PacketWriter();
            w.Write(NetCrypto.GoneProof(target.SessionId, joining.Token));
            w.Write((byte)target.Joining.Count);
            for (int i = 0; i < target.Joining.Count; i++)
            {
                w.Write((byte)target.Joining[i].PlayerIndex);
                w.Write(target.Joining[i].Gamertag);
            }
            joining.Write(w.ToArray());
        }

        private bool Fail()
        {
            // the host may only be busy, and would let this machine in later
            for (int n = 0; n < 3; n++) NetTransport.SendRaw(target.Ip, target.Port, joining.Cancel());
            joining.Wipe();
            NetRelay.Stop(target.SessionId);
            return true;
        }

        protected override bool Step()
        {
            if (joining == null) { if (target != null) NetRelay.Stop(target.SessionId); return true; }
            long now = Native.Ticks();
            NetPacket p;
            NetTransport.BeginPoll();
            while ((p = NetTransport.Receive()) != null)
            {
                if (p.Id != target.SessionId || p.Ip != target.Ip || p.Port != target.Port) continue;
                if (p.Length < NetHandshake.KeyAt + 16) continue;
                ulong token = p.Reader.ReadUInt64();
                if (token != joining.Token)
                {
                    // this program was in the session before it was restarted, and the host does not know yet
                    if (p.Type == NetPacketType.Data) NetTransport.Reply(p, NetPacketType.Gone, token, NetCrypto.GoneProof(p.Id, token));
                    continue;
                }
                // in an open game anybody on the network can send this, so an Accept counts more
                if (p.Type == NetPacketType.Refuse && refused == 0 && joining.IsRefusal(p)) refused = now;
                if (p.Type != NetPacketType.Accept) continue;
                NetKeys keys = joining.Open(p);
                if (keys == null) continue;
                try { Session = new NetworkSession(target, joining.Token, keys, p.Reader); }
                catch (Exception) { keys.Wipe(); return Fail(); }
                joining.Wipe();
                return true;
            }
            if (now - started > GiveUpAfter || (refused != 0 && now - refused > RefusalWait)) return Fail();
            if (lastSent == 0 || now - lastSent > RepeatEvery)
            {
                lastSent = now;
                NetTransport.SendRaw(target.Ip, target.Port, joining.Join);
            }
            return false;
        }
    }

    public sealed class NetworkSession : IDisposable
    {
        internal const byte HostMachine = 1;
        private const long Timeout = 30 * NetTransport.Second;      // loading a level stops the game loop for seconds
        private const long NeverHeardTimeout = 3 * NetTransport.Second;      // since its last Join; it answers at once, and repeats the Join until then
        private const long NeverHeardAtAll = 8 * NetTransport.Second;        // longer than a JoinOperation lasts
        private const int MaxUnheardPerAddress = 2;
        private const int MaxTag = 20, MaxPlayersPerMachine = 4, MostGamers = 31;      // 31 as in XNA
        private const int MaxJoinsPerSecond = 8;      // a Join is repeated, so one that is ignored only comes later
        private const int MaxJoinsPerAddress = 2;     // in a second: one player must not keep out all others
        private const int MaxJoinsPerUpdate = 2;      // a key exchange takes milliseconds on the PS3
        private const int MaxFailures = 10;
        private const long Aftermath = 5 * NetTransport.Second;

        // messages inside a connection
        private const byte MsgGameData = 1, MsgJoined = 2, MsgLeft = 3, MsgState = 4, MsgAddGamer = 5;

        private enum ChangeKind { Joined, Left, Started, Ended, SessionEnded }
        private sealed class Change
        {
            internal ChangeKind Kind;
            internal NetworkGamer Gamer;
            internal NetworkSessionEndReason Reason;
            internal bool Waited;
        }

        private readonly List<NetworkGamer> all = new List<NetworkGamer>(), remote = new List<NetworkGamer>();
        private readonly List<LocalNetworkGamer> local = new List<LocalNetworkGamer>();
        private readonly GamerCollection<NetworkGamer> allGamers, remoteGamers;
        private readonly GamerCollection<LocalNetworkGamer> localGamers;
        private static readonly GamerCollection<NetworkGamer> nobody = new GamerCollection<NetworkGamer>(new List<NetworkGamer>());
        private static Thread gameThread;      // the thread that calls Update
        /// <summary>Runs one frame of the game, network included; false when the game is ending. Set by Game.Run.</summary>
        internal static WaitingFrame FrameWhileWaiting;
        internal delegate bool WaitingFrame();
        internal const long LongGap = 2 * NetTransport.Second;
        private const long LoadedAfter = 5 * NetTransport.Second;
        private static Thread waiter;          // the loader thread that is waiting, and since when
        private static long waitingSince;
        private readonly List<NetworkGamer> roster = new List<NetworkGamer>();      // all, plus those whose GamerJoined is still to come
        private readonly List<NetworkMachine> machines = new List<NetworkMachine>();
        internal readonly List<NetConnection> connections = new List<NetConnection>();
        private readonly Queue<Change> changes = new Queue<Change>();
        private readonly uint id;
        private readonly bool host;
        private readonly byte machineId;
        private readonly int maxGamers;
        private readonly NetworkSessionProperties properties;
        private NetworkSessionState state = NetworkSessionState.Lobby;
        private byte nextGamer = 1, nextMachine = HostMachine + 1;
        private bool disposed, created;
        internal readonly NetHosting hosting;                   // host: the session's keys
        // host: Joins that had their answer (nobody can bring a player back with a copy), and those taken back
        private readonly ulong[] cancelledTokens = new ulong[16];
        private readonly UsedTokens usedByInvited = new UsedTokens(), usedByAnybody = new UsedTokens();
        /// <summary>Two of them, so that strangers cannot push out the tokens of invited players with a flood of Joins.</summary>
        private sealed class UsedTokens
        {
            private readonly ulong[] tokens = new ulong[4096];
            private int count;
            internal void Add(ulong token) { tokens[count++ % tokens.Length] = token; }
            internal bool Has(ulong token) { return Contains(tokens, count, token); }
        }
        private sealed class Farewell { internal ulong Token; internal byte[] Leave; }
        private readonly List<Farewell> closed = new List<Farewell>();      // a sealed Leave for each of the last ones
        private const long WaitForGone = 2 * NetTransport.Second;
        private int cancelledCount, badPackets, joinsNow;
        internal int joins;                 // key exchanges in this second, and for whom
        private readonly uint[] joinsFrom = new uint[MaxJoinsPerSecond];
        private readonly NetRules rules;
        private readonly NetBans bans = new NetBans();
        private long joinSecond;
        internal NetworkGamer Reading;      // who sent the message that the game is reading now
        private int failures;               // exceptions of the game that nobody's message explains
        private long lastCompany;           // when another machine was last here
        private long lastUpdate = Native.Ticks();
        internal static NetworkSession current;
        private EventHandler<GamerJoinedEventArgs> gamerJoined;
        private float simulatedLoss;

        public static event EventHandler<InviteAcceptedEventArgs> InviteAccepted;
        public event EventHandler<GameStartedEventArgs> GameStarted;
        public event EventHandler<GameEndedEventArgs> GameEnded;
        /// <summary>As in XNA, a new handler is called at once for every player already in the session.</summary>
        public event EventHandler<GamerJoinedEventArgs> GamerJoined
        {
            add
            {
                gamerJoined += value;
                for (int i = 0; i < all.Count; i++) value(this, new GamerJoinedEventArgs(all[i]));
            }
            remove { gamerJoined -= value; }
        }
        public event EventHandler<GamerLeftEventArgs> GamerLeft;
        public event EventHandler<NetworkSessionEndedEventArgs> SessionEnded;

        private NetworkSession(bool host, uint id, byte machineId, int maxGamers, NetworkSessionProperties properties)
        {
            allGamers = new GamerCollection<NetworkGamer>(all);
            remoteGamers = new GamerCollection<NetworkGamer>(remote);
            localGamers = new GamerCollection<LocalNetworkGamer>(local);
            this.host = host;
            this.id = id;
            this.machineId = machineId;
            this.maxGamers = maxGamers;
            this.properties = properties;
            if (gameThread == null) gameThread = Thread.CurrentThread;
            AllowJoinInProgress = true;
            rules = new NetRules(host);
            NetRelay.StopOthers(id);
        }

        /// <summary>The program is ending: tell the other machines instead of letting them time out.</summary>
        internal static void LeaveCurrent() { if (current != null) current.Dispose(); }

        /// <summary>A new session with this machine as the host.</summary>
        internal NetworkSession(NetHosting hosting, List<SignedInGamer> gamers, int maxGamers, NetworkSessionProperties properties)
            : this(true, hosting.Session, HostMachine, maxGamers, properties)
        {
            this.hosting = hosting;
            for (int i = 0; i < gamers.Count; i++)
                AddToRoster(NewGamerId(), HostMachine, (byte)gamers[i].PlayerIndex, UniqueTag(gamers[i].Gamertag));
            created = true;
            current = this;
            Native.Log("net: hosting session on port " + Native.NetPort().ToString());
        }

        /// <summary>Joined another machine's session: the text of the host's Accept packet.</summary>
        internal NetworkSession(AvailableNetworkSession target, ulong token, NetKeys keys, PacketReader r)
            : this(false, target.SessionId, r.ReadByte(), r.ReadByte(), target.Properties)
        {
            state = ReadState(r);
            connections.Add(new NetConnection(target.Ip, target.Port, HostMachine, id, token, keys, r.ReadBytes(NetCrypto.TagSize)));
            int count = r.ReadByte();
            for (int i = 0; i < count; i++) ReadGamer(r);
            if (maxGamers > MostGamers) throw new NetworkException("Invalid number of players.");
            if (local.Count == 0) throw new NetworkException("The host left this machine out.");
            created = true;
            current = this;
            connections[0].Update(Native.Ticks());      // the host keeps the place for a machine that is heard
            Native.Log("net: joined the session of " + all[0].Gamertag + " as machine " + machineId.ToString());
        }

        // ---- creating, finding, joining

        private static List<SignedInGamer> ToList(IEnumerable<SignedInGamer> gamers)
        {
            List<SignedInGamer> l = new List<SignedInGamer>();
            foreach (SignedInGamer g in gamers) l.Add(g);
            return l;
        }

        private static NetworkSession CreateOrNull(NetworkSessionType type, List<SignedInGamer> gamers, int maxGamers, NetworkSessionProperties properties)
        {
            if (type != NetworkSessionType.SystemLink && type != NetworkSessionType.PlayerMatch) return null;
            if (!NetTransport.Open()) return null;
            NetHosting hosting = NetHosting.Create(NetCrypto.RoomKey());
            if (hosting == null) return null;
            return new NetworkSession(hosting, gamers, maxGamers, properties ?? new NetworkSessionProperties());
        }

        public static NetworkSession Create(NetworkSessionType sessionType, int maxLocalGamers, int maxGamers)
        {
            List<SignedInGamer> gamers = new List<SignedInGamer>();
            for (int i = 0; i < Gamer.SignedInGamers.Count && i < maxLocalGamers; i++) gamers.Add(Gamer.SignedInGamers[i]);
            NetworkSession s = CreateOrNull(sessionType, gamers, maxGamers, null);
            if (s == null) throw new NetworkNotAvailableException();
            return s;
        }
        public static IAsyncResult BeginCreate(NetworkSessionType sessionType, IEnumerable<SignedInGamer> localGamers, int maxGamers, int privateGamerSlots, NetworkSessionProperties sessionProperties, AsyncCallback callback, object asyncState)
        {
            NetworkSession s = CreateOrNull(sessionType, ToList(localGamers), maxGamers, sessionProperties);
            if (s != null) s.PrivateGamerSlots = privateGamerSlots;
            return new CreateOperation(s, callback);
        }
        public static NetworkSession EndCreate(IAsyncResult result)
        {
            CreateOperation op = (CreateOperation)result;
            if (op.Session == null) throw new NetworkNotAvailableException();
            return op.Session;
        }

        public static IAsyncResult BeginFind(NetworkSessionType sessionType, IEnumerable<SignedInGamer> localGamers, NetworkSessionProperties searchProperties, AsyncCallback callback, object asyncState)
        { return new FindOperation(searchProperties ?? new NetworkSessionProperties(), ToList(localGamers), callback); }
        public static AvailableNetworkSessionCollection EndFind(IAsyncResult result)
        {
            FindOperation op = (FindOperation)result;
            op.Finish();
            if (!op.Online) throw new NetworkNotAvailableException();
            Native.Log("net: found " + op.Found.Count.ToString() + " session(s), " + op.FromCellLink.ToString() + " of them from CellLink");
            return new AvailableNetworkSessionCollection(op.Found);
        }

        public static IAsyncResult BeginJoin(AvailableNetworkSession availableSession, AsyncCallback callback, object asyncState)
        {
            // a session from CellLink's server can be in another house: then it is reached through CellLink's relay
            if (availableSession != null && availableSession.Relay != null && !NetRelay.Use(availableSession.Relay, availableSession.SessionId))
            {
                Native.Log("net: the relay to this session cannot be used");
                return new JoinOperation(null, callback);
            }
            return new JoinOperation(availableSession, callback);
        }
        public static NetworkSession EndJoin(IAsyncResult result)
        {
            JoinOperation op = (JoinOperation)result;
            op.Finish();
            if (op.Session == null) throw new NetworkException("The session could not be joined.");
            return op.Session;
        }

        /// <summary>False: the game does not listen yet, so an invitation has to wait.</summary>
        internal static bool AcceptsInvitations { get { return InviteAccepted != null; } }
        internal static void RaiseInviteAccepted(SignedInGamer gamer) { InviteAccepted(null, new InviteAcceptedEventArgs(gamer, false)); }
        public static NetworkSession JoinInvited(int maxLocalGamers)
        {
            List<SignedInGamer> gamers = new List<SignedInGamer>();
            for (int i = 0; i < Gamer.SignedInGamers.Count && i < maxLocalGamers; i++) gamers.Add(Gamer.SignedInGamers[i]);
            return EndJoinInvited(BeginJoinInvited(gamers, null, null));
        }
        /// <summary>Joins the session of the last InviteAccepted. The game does not expect an exception here: End throws it.</summary>
        public static IAsyncResult BeginJoinInvited(IEnumerable<SignedInGamer> localGamers, AsyncCallback callback, object asyncState)
        {
            AvailableNetworkSession target = NetCellLink.Current.TakeInvited(ToList(localGamers));
            JoinOperation op = new JoinOperation(target, callback);
            if (target != null) NetCrypto.Wipe(target.Room);      // the operation has its own copy
            return op;
        }
        public static NetworkSession EndJoinInvited(IAsyncResult result) { return EndJoin(result); }

        // ---- the game's side

        public void AddLocalGamer(SignedInGamer gamer)
        {
            if (roster.Count >= maxGamers) throw new NetworkException("The session is full.");
            if (host)
            {
                TellOthers(GamerMessage(AddToRoster(NewGamerId(), HostMachine, (byte)gamer.PlayerIndex, UniqueTag(gamer.Gamertag))));
                return;
            }
            PacketWriter w = new PacketWriter();
            w.Write(MsgAddGamer);
            w.Write((byte)gamer.PlayerIndex);
            w.Write(gamer.Gamertag);
            TellOthers(w.ToArray());
        }

        public void StartGame() { SetState(NetworkSessionState.Playing); }
        public void EndGame() { SetState(NetworkSessionState.Lobby); }
        private static NetworkSessionState ReadState(PacketReader r)
        {
            return r.ReadByte() == (byte)NetworkSessionState.Playing ? NetworkSessionState.Playing : NetworkSessionState.Lobby;
        }
        private void SetState(NetworkSessionState s)
        {
            if (!host) throw new InvalidOperationException("Only the host can start or end the game.");
            if (state == s) return;
            StateChanged(s);
            TellOthers(new byte[] { MsgState, (byte)s });
        }
        private void StateChanged(NetworkSessionState s)
        {
            if (state == s) return;
            state = s;
            AddChange(s == NetworkSessionState.Playing ? ChangeKind.Started : ChangeKind.Ended, null);
        }

        internal void SendGameData(LocalNetworkGamer from, NetworkGamer to, byte[] payload, SendDataOptions options)
        {
            if (disposed || to.Gone) return;
            LocalNetworkGamer l = to as LocalNetworkGamer;
            if (l != null) { l.Deliver(payload, from); return; }
            NetConnection c = ConnectionOf(host ? to.Machine.Id : HostMachine);
            if (c == null) return;
            byte[] m = new byte[payload.Length + 3];
            m[0] = MsgGameData;
            m[1] = from.Id;
            m[2] = to.Id;
            rules.Sent(from, to.IsHost, payload, Native.Ticks());
            Array.Copy(payload, 0, m, 3, payload.Length);
            if ((options & SendDataOptions.Reliable) != 0) c.SendReliable(m); else c.SendUnreliable(m);
        }

        public void Update()
        {
            if (disposed) return;
            Reading = null;
            // while this machine was loading it could not listen: that time does not count as the others' silence
            long now = Native.Ticks(), away = now - lastUpdate;
            if (away > NetTransport.Second)
                for (int i = 0; i < connections.Count; i++) connections[i].LastReceived += away;
            lastUpdate = now;
            joinsNow = 0;

            NetPacket p;
            NetTransport.BeginPoll();
            while ((p = NetTransport.Receive()) != null)
            {
                // a damaged or foreign packet must not end the session
                try { Handle(p); } catch (Exception e) { LogBad("packet", e); }
            }
            now = Native.Ticks();
            if (connections.Count > 0) lastCompany = now;
            for (int i = connections.Count - 1; i >= 0; i--)
            {
                NetConnection c = connections[i];
                c.Update(now);
                if (host && rules.NeverPlayed(c.Machine, now))
                {
                    Native.Log("net: machine " + c.Machine.ToString() + " takes a place but does not play");
                    Drop(c);
                    continue;
                }
                bool late = c.Heard || !host ? now - c.LastReceived > Timeout : now - c.LastReceived > NeverHeardTimeout || now - c.Created > NeverHeardAtAll;
                if (!c.Stuck && !late) continue;
                Native.Log("net: machine " + c.Machine.ToString() + (c.Stuck ? " acknowledges nothing" : " timed out"));
                Drop(c);
            }
            RaiseChanges();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            for (int i = 0; i < connections.Count; i++) connections[i].SendLeave();
            CloseAll();
            NetRelay.Stop(id);
            if (hosting != null) hosting.Wipe();
            state = NetworkSessionState.Ended;
            NetTransport.Loss = 0f;
            Native.Log("net: left the session");
        }

        /// <summary>Who is at the other end, as far as that is known. An account id belongs in here.</summary>
        private static NetIdentity Who(uint ip, ulong token) { return new NetIdentity(ip, token); }

        /// <summary>The other side went on breaking the game's rules (NetRules): the host removes and bans it, a client leaves.</summary>
        private void Expel(NetConnection c)
        {
            // not c.Ip: that follows the machine's packets, and it could write somebody else's address on them
            if (host) bans.Add(Who(c.JoinedFrom, c.Token));
            Native.Log(host ? "net: rules: machine " + c.Machine.ToString() + " REMOVED and banned for this session" : "net: rules: LEAVING, the host breaks the rules");
            Drop(c);
        }

        /// <summary>This side ends the connection.</summary>
        private void Drop(NetConnection c)
        {
            c.SendLeave();
            if (host) RemoveMachine(c); else End(NetworkSessionEndReason.Disconnected);
        }

        // ---- exceptions of the game

        /// <summary>
        /// The game trusts what other players send: a wrong index in a message ends in an exception that it does
        /// not catch. Called by Game.Run for an exception that left the game's Update or Draw. True: another
        /// player can be the cause, go on. The message is then lost, and the host drops a machine that sends more
        /// such messages; a client can only leave a host that does. Bad values that the game has already
        /// stored fail later, without a message: then the session ends. Without other players, or for longer than
        /// they explain, the exception is the game's own.
        /// </summary>
        internal static bool Recover(Exception e)
        {
            NetworkSession s = current;
            if (s == null || s.lastCompany == 0 || Native.Ticks() - s.lastCompany > Aftermath) return false;
            NetworkGamer from = s.Reading;
            s.Reading = null;
            s.LogBad(from != null ? "message of " + from.Gamertag : "state", e);
            if (s.disposed || s.state == NetworkSessionState.Ended) return true;
            if (from != null && !(from is LocalNetworkGamer))
            {
                NetConnection c = s.ConnectionOf(from.Machine.Id);
                if (++from.Machine.Failures > MaxFailures && c != null) s.Drop(c);
                return true;
            }
            if (++s.failures <= MaxFailures) return true;
            for (int i = 0; i < s.connections.Count; i++) s.connections[i].SendLeave();
            s.End(NetworkSessionEndReason.Disconnected);
            return true;
        }

        // ---- for CellLink's status file

        /// <summary>The session that this program is in now, or null.</summary>
        internal static NetworkSession Live { get { return current == null || current.disposed || current.state == NetworkSessionState.Ended ? null : current; } }
        internal uint Id { get { return id; } }

        /// <summary>The lines about this session, as CellLink's contract has them. The invite secret goes nowhere else.</summary>
        internal void Describe(NetStatusText t)
        {
            t.Line("session").Hex(id).End();
            t.Line("role").Add(host ? "host" : "client").End();
            t.Line("players").Add(roster.Count).End();
            t.Line("max").Add(maxGamers).End();
            if (host)
            {
                t.Line("port").Add(Native.NetPort()).End();
                t.Line("hostkey").Hex(hosting.SessionKey).End();
                t.Line("invite").Hex(hosting.Invite).End();
                t.Line("open").Add(CanJoin(1, roster.Count, hosting.Room != NetCrypto.NoKey) ? 1 : 0).End();
            }
            for (int i = 0; i < roster.Count && t.HasRoomForPlayer; i++)
            {
                // a client knows no address but the host's
                NetConnection c = ConnectionOf(roster[i].Machine.Id);
                t.Line("player").Add(roster[i].Gamertag).Add(",");
                if (c == null) t.Add("-").End(); else t.Address(c.Ip).End();
            }
        }

        // ---- packets

        private void LogBad(string what, Exception e)
        {
            if (++badPackets <= 20) Native.Log("net: bad " + what + ": " + e.Message);
        }

        private NetConnection ConnectionAt(uint ip, int port)
        {
            for (int i = 0; i < connections.Count; i++) if (connections[i].Ip == ip && connections[i].Port == port) return connections[i];
            return null;
        }

        private NetConnection ConnectionWith(ulong token)
        {
            for (int i = 0; i < connections.Count; i++) if (connections[i].Token == token) return connections[i];
            return null;
        }

        private void Handle(NetPacket p)
        {
            if (p.Type == NetPacketType.Find) { if (host) AnswerFind(p); return; }
            if (p.Type == NetPacketType.Join) { if (host && p.Id == id) AnswerJoin(p); return; }
            if (p.Type == NetPacketType.Cancel) { if (host && p.Id == id) CancelJoin(p); return; }
            if (p.Type != NetPacketType.Data && p.Type != NetPacketType.Leave && p.Type != NetPacketType.Gone) return;

            ulong token = p.Reader.ReadUInt64();
            NetConnection c = p.Id == id ? ConnectionWith(token) : null;
            if (c == null) { if (p.Type == NetPacketType.Data) AnswerStranger(p, token); return; }
            // nothing may change before this: anybody can have sent the packet
            if (p.Type == NetPacketType.Gone)
            {
                if (p.Length != NetHandshake.KeyAt + 16 || NativeCrypto.Equal16(p.Data, NetHandshake.KeyAt, c.GoneProof, 0) == 0) return;
            }
            else if (!c.Open(p)) return;
            if (p.Type != NetPacketType.Data)
            {
                if (host) RemoveMachine(c); else End(NetworkSessionEndReason.HostEndedSession);
                return;
            }
            c.Receive(p);
            NetMessage m;
            while (connections.Contains(c) && (m = c.NextMessage()) != null)
            {
                try { HandleMessage(c, m); } catch (Exception e) { LogBad("message", e); }
            }
        }

        /// <summary>Private slots are for invited players: they know the room key or this session's invite secret.</summary>
        private int SlotsFor(bool invited) { return invited ? maxGamers : maxGamers - PrivateGamerSlots; }
        private bool CanJoin(int count, int present, bool invited)
        {
            return state != NetworkSessionState.Ended && present + count <= SlotsFor(invited) && (state == NetworkSessionState.Lobby || AllowJoinInProgress);
        }

        private static bool Contains(ulong[] tokens, int count, ulong token)
        {
            for (int i = 0; i < tokens.Length && i < count; i++) if (tokens[i] == token) return true;
            return false;
        }

        /// <summary>
        /// Data from a machine that is not connected, so that nobody stays in a session that is gone. One
        /// that was here gets its Leave again. Of other sessions this program knows nothing any more.
        /// </summary>
        private void AnswerStranger(NetPacket p, ulong token)
        {
            if (p.Length < NetConnection.ClearSize + NetCrypto.TagSize) return;      // no answer is longer than its question
            // A host must not say Gone for its own session: a token can be seen before its Join is here.
            if (p.Id != id || !host) { NetTransport.Reply(p, NetPacketType.Gone, token, NetCrypto.GoneProof(p.Id, token)); return; }
            for (int i = 0; i < closed.Count; i++) if (closed[i].Token == token) NetTransport.Reply(p, closed[i].Leave);
        }

        private void Close(NetConnection c)
        {
            Farewell f = new Farewell();
            f.Token = c.Token;
            f.Leave = c.Close();
            if (f.Leave != null) closed.Add(f);
            if (closed.Count > 16) closed.RemoveAt(0);
        }
        private void CloseAll()
        {
            for (int i = 0; i < connections.Count; i++) Close(connections[i]);
            connections.Clear();
        }

        private void AnswerFind(NetPacket p)
        {
            // Friends behind a relay have a ticket. The answer holds what one needs to join, and neither the relay
            // nor a member without a ticket may learn that.
            if (NetRelay.IsMember(p.Ip)) return;
            byte round = p.Reader.ReadByte();
            NetworkSessionProperties search = NetworkSessionProperties.Read(p.Reader);
            if (!properties.Matches(search) || !NetCrypto.CheckRoomTag(p, hosting.Room)) return;
            // players of a program that was restarted there do not keep it out of a full session
            int present = PresentWithout(ConnectionAt(p.Ip, p.Port));
            // a private game is one whose free slots are all reserved for invited players
            if (!CanJoin(1, present, hosting.Room != NetCrypto.NoKey) || bans.Contains(Who(p.Ip, 0))) return;
            PacketWriter w = NetTransport.Begin(NetPacketType.Found, p.Id);
            w.Write(round);
            w.Write(id);
            w.Write(hosting.SessionKey);
            properties.Write(w);
            NetCrypto.AddRoomTag(w, hosting.Room);
            NetTransport.Reply(p, w.ToArray());
        }
        private int PresentWithout(NetConnection c)
        {
            int present = roster.Count;
            for (int i = 0; c != null && i < roster.Count; i++) if (roster[i].Machine.Id == c.Machine) present--;
            return present;
        }

        /// <summary>The player gave up. Only who made the Join knows the secret that its token was made from.</summary>
        private void CancelJoin(NetPacket p)
        {
            if (!hosting.IsCancel(p)) return;
            ulong token = p.Reader.ReadUInt64();
            NetConnection c = ConnectionWith(token);
            if (c != null) RemoveMachine(c);
            else cancelledTokens[cancelledCount++ % cancelledTokens.Length] = token;      // its Join may still be on the way
        }

        private void AnswerJoin(NetPacket p)
        {
            // cheap checks first: a key exchange is only done for a Join that can succeed
            if (p.Length != NetHandshake.JoinSize) return;
            ulong token = p.Reader.ReadUInt64();
            // who knows neither the room key nor the invite secret gets the same answer as when the session is full
            // behind a relay only an invitation counts: an open game's public key is no secret
            if (!hosting.IsProven(p) || (NetRelay.IsMember(p.Ip) && !hosting.Invited)) { NetTransport.Reply(p, NetPacketType.Refuse, token, hosting.Refusal(p)); return; }
            NetConnection same = ConnectionWith(token);
            if (same != null)
            {
                // The Accept was lost, or a copy of the Join was faster than the Join. It gets the same Accept,
                // which only the player can read; see NetConnection.Open.
                if (same.Join == null || !IsCopy(p, same.Join)) return;
                if (!same.Heard) same.LastReceived = Native.Ticks();
                NetTransport.Reply(p, same.Accepted);
                return;
            }
            NetConnection old = ConnectionAt(p.Ip, p.Port);
            if (Contains(cancelledTokens, cancelledCount, token)) return;      // a copy that came late
            UsedTokens usedTokens = hosting.Invited ? usedByInvited : usedByAnybody;
            bool used = usedTokens.Has(token);
            if (used || !CanJoin(1, PresentWithout(old), hosting.Invited) || bans.Contains(Who(p.Ip, token)))
            {
                if (!used) usedTokens.Add(token);
                NetTransport.Reply(p, NetPacketType.Refuse, token, hosting.Refusal(p));
                return;
            }
            long now = Native.Ticks();
            // A player is at this address. If the program there was restarted, it answers the old connection's
            // next packet with Gone, and then its place is free. Anybody can write this address on a packet, so
            // the Join itself removes nobody, and the player there does not keep out others for long.
            if (old != null)
            {
                if (old.Contested == 0 || now - old.Contested > 5 * WaitForGone) old.Contested = now;
                if (now - old.Contested < WaitForGone || !CanJoin(1, roster.Count, hosting.Invited)) return;
            }
            int unheard = 0;
            for (int i = 0; i < connections.Count; i++) if (!connections[i].Heard && connections[i].JoinedFrom == p.Ip) unheard++;
            if (unheard >= MaxUnheardPerAddress) return;      // its Join is repeated
            if (now - joinSecond > NetTransport.Second) { joinSecond = now; joins = 0; }
            if (joins >= MaxJoinsPerSecond || joinsNow >= MaxJoinsPerUpdate) return;      // it will be repeated
            int already = 0;
            for (int i = 0; i < joins; i++) if (joinsFrom[i] == p.Ip) already++;
            if (already >= MaxJoinsPerAddress) return;
            joinsFrom[joins++] = p.Ip;
            joinsNow++;
            byte[] join = hosting.Open(p);
            if (join == null) return;
            usedTokens.Add(token);
            try { Admit(p, token, join, now); }
            finally { hosting.WipeJoin(); }
        }

        private static bool IsCopy(NetPacket p, byte[] join)
        {
            for (int i = 0; i < join.Length; i++) if (p.Data[i] != join[i]) return false;
            return true;
        }

        private void Admit(NetPacket p, ulong token, byte[] join, long now)
        {
            byte[] goneProof = p.Reader.ReadBytes(NetCrypto.TagSize);
            int count = p.Reader.ReadByte();
            if (count < 1 || count > MaxPlayersPerMachine) throw new NetworkException("Invalid number of players.");
            byte[] players = new byte[count];
            string[] tags = new string[count];
            for (int i = 0; i < count; i++) { players[i] = p.Reader.ReadByte(); tags[i] = CheckTag(p.Reader.ReadString()); }
            byte[] myProof = NetCrypto.GoneProof(id, token);
            byte[] secret = NetCrypto.Random(NetCrypto.KeySize);
            if (myProof == null || secret == null || !CanJoin(count, roster.Count, hosting.Invited))
            {
                Array.Copy(join, p.Data, join.Length);      // as it came: the proof is made over that
                NetTransport.Reply(p, NetPacketType.Refuse, token, hosting.Refusal(p));
                return;
            }

            byte machine = NewMachineId();
            int first = roster.Count;
            for (int i = 0; i < count; i++) AddToRoster(NewGamerId(), machine, players[i], UniqueTag(tags[i]));
            PacketWriter w = new PacketWriter();
            w.Write(machine);
            w.Write((byte)maxGamers);
            w.Write((byte)state);
            w.Write(myProof);
            w.Write((byte)roster.Count);
            for (int i = 0; i < roster.Count; i++) WriteGamer(w, roster[i]);
            byte[] accept;
            NetKeys keys = hosting.Accept(join, w.ToArray(), secret, out accept);
            NetConnection c = new NetConnection(p.Ip, p.Port, machine, id, token, keys, goneProof);
            c.Accepted = accept;
            c.Join = join;
            c.Invited = hosting.Invited;
            for (int i = first; i < roster.Count; i++) TellOthers(GamerMessage(roster[i]));
            connections.Add(c);
            rules.NewMachine(machine, now);
            NetTransport.SendRaw(p.Ip, p.Port, accept);
            Native.Log("net: " + roster[roster.Count - 1].Gamertag + " joined as machine " + machine.ToString());
        }

        private void HandleMessage(NetConnection c, NetMessage m)
        {
            byte[] data = m.Data;
            if (data.Length < 2) return;
            if (data[0] == MsgGameData) { HandleGameData(c, m); return; }

            PacketReader r = new PacketReader();
            r.Load(data);
            r.ReadByte();
            if (host)
            {
                if (data[0] != MsgAddGamer) return;
                byte player = r.ReadByte();
                string tag = CheckTag(r.ReadString());
                if (player >= MaxPlayersPerMachine) return;
                for (int i = 0; i < roster.Count; i++) if (roster[i].Machine.Id == c.Machine && roster[i].Player == player) return;
                if (roster.Count < SlotsFor(c.Invited)) TellOthers(GamerMessage(AddToRoster(NewGamerId(), c.Machine, player, UniqueTag(tag))));
                return;
            }
            if (data[0] == MsgJoined) ReadGamer(r);
            else if (data[0] == MsgLeft) RemoveGamer(InRoster(r.ReadByte()));
            else if (data[0] == MsgState) StateChanged(ReadState(r));
        }

        private void HandleGameData(NetConnection c, NetMessage m)
        {
            byte[] data = m.Data;
            if (data.Length < 3) return;
            NetworkGamer from = InRoster(data[1]), to = InRoster(data[2]);
            if (from == null || to == null) return;
            long now = Native.Ticks();
            if (host ? from.Machine.Id != c.Machine : from.Machine.Id == machineId)
            {
                rules.PretendsToBeAnother(c.Machine, now);
                if (rules.Guilty(c.Machine)) Expel(c);
                return;
            }
            byte[] payload = new byte[data.Length - 3];
            Array.Copy(data, 3, payload, 0, payload.Length);
            byte[] allowed = rules.Check(from, to.IsHost, payload, now);
            if (rules.Guilty(c.Machine)) { Expel(c); return; }
            if (allowed == null) return;
            LocalNetworkGamer l = to as LocalNetworkGamer;
            if (l != null) { l.Deliver(allowed, from); return; }
            NetConnection next = host ? ConnectionOf(to.Machine.Id) : null;
            if (next == null || next == c) return;
            if (allowed != payload)
            {
                data = new byte[allowed.Length + 3];
                Array.Copy(m.Data, data, 3);
                Array.Copy(allowed, 0, data, 3, allowed.Length);
            }
            if (m.Reliable) next.SendReliable(data); else next.SendUnreliable(data);
        }

        private void TellOthers(byte[] message)
        {
            for (int i = 0; i < connections.Count; i++) connections[i].SendReliable(message);
        }

        private NetConnection ConnectionOf(byte machine)
        {
            for (int i = 0; i < connections.Count; i++) if (connections[i].Machine == machine) return connections[i];
            return null;
        }

        // ---- players

        /// <summary>Only what xna_net_player_name lets through: the game's fonts have no other characters for sure.</summary>
        internal static string CheckTag(string tag)
        {
            if (tag.Length == 0 || tag.Length > MaxTag) throw new NetworkException("Invalid gamertag.");
            for (int i = 0; i < tag.Length; i++)
            {
                char c = tag[i];
                if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_' || c == ' ')) throw new NetworkException("Invalid gamertag.");
            }
            return tag;
        }

        private string UniqueTag(string tag)
        {
            string t = tag;
            for (int n = 2; ; n++)
            {
                bool used = false;
                for (int i = 0; i < roster.Count; i++) if (roster[i].Gamertag == t) used = true;
                if (!used) return t;
                string number = " " + n.ToString();
                t = tag.Substring(0, Math.Min(tag.Length, MaxTag - number.Length)) + number;
            }
        }

        private byte NewGamerId()
        {
            while (nextGamer == 0 || InRoster(nextGamer) != null) nextGamer++;
            return nextGamer++;
        }

        private byte NewMachineId()
        {
            while (nextMachine <= HostMachine || ConnectionOf(nextMachine) != null) nextMachine++;
            return nextMachine++;
        }

        private NetworkGamer InRoster(byte gamer)
        {
            for (int i = 0; i < roster.Count; i++) if (roster[i].Id == gamer) return roster[i];
            return null;
        }

        private NetworkGamer AddToRoster(byte gamer, byte machine, byte player, string tag)
        {
            NetworkMachine m = null;
            for (int i = 0; i < machines.Count; i++) if (machines[i].Id == machine) m = machines[i];
            if (m == null) { m = new NetworkMachine(machine); machines.Add(m); }
            NetworkGamer g;
            SignedInGamer signedIn = machine == machineId ? Gamer.SignedInGamers[(PlayerIndex)player] : null;
            if (signedIn != null)
            {
                g = new LocalNetworkGamer(this, signedIn, tag, gamer, m);
            }
            else g = new NetworkGamer(tag, gamer, m);
            g.Player = player;
            rules.NewPlayer(gamer);
            roster.Add(g);
            if (created) AddChange(ChangeKind.Joined, g); else Announce(g);
            return g;
        }

        private void Announce(NetworkGamer g)
        {
            g.Announced = true;
            all.Add(g);
            LocalNetworkGamer l = g as LocalNetworkGamer;
            if (l != null) local.Add(l); else remote.Add(g);
        }

        private static void WriteGamer(PacketWriter w, NetworkGamer g)
        {
            w.Write(g.Id);
            w.Write(g.Machine.Id);
            w.Write(g.Player);
            w.Write(g.Gamertag);
        }
        private static byte[] GamerMessage(NetworkGamer g)
        {
            PacketWriter w = new PacketWriter();
            w.Write(MsgJoined);
            WriteGamer(w, g);
            return w.ToArray();
        }
        private void ReadGamer(PacketReader r)
        {
            byte gamer = r.ReadByte(), machine = r.ReadByte(), player = r.ReadByte();
            string tag = CheckTag(r.ReadString());
            if (InRoster(gamer) == null && roster.Count < maxGamers) AddToRoster(gamer, machine, player, tag);
        }

        private void RemoveGamer(NetworkGamer g)
        {
            if (g == null) return;
            roster.Remove(g);
            g.Gone = true;
            AddChange(ChangeKind.Left, g);
        }

        private void RemoveMachine(NetConnection c)
        {
            connections.Remove(c);
            Close(c);
            for (int i = roster.Count - 1; i >= 0; i--)
            {
                NetworkGamer g = roster[i];
                if (g.Machine.Id != c.Machine) continue;
                RemoveGamer(g);
                TellOthers(new byte[] { MsgLeft, g.Id });
                Native.Log("net: " + g.Gamertag + " left");
            }
        }

        // ---- events

        private Change AddChange(ChangeKind kind, NetworkGamer gamer)
        {
            Change c = new Change();
            c.Kind = kind;
            c.Gamer = gamer;
            changes.Enqueue(c);
            return c;
        }

        /// <summary>A client lost its host.</summary>
        private void End(NetworkSessionEndReason reason)
        {
            CloseAll();
            state = NetworkSessionState.Ended;
            AddChange(ChangeKind.SessionEnded, null).Reason = reason;
        }

        private void RaiseChanges()
        {
            int waiting = changes.Count;
            while (waiting-- > 0 && !disposed)
            {
                // The game reads its data after Update. Data that came before a player joined knows nothing of
                // that player, so it is read first: after a stall both are here at once.
                Change c = changes.Peek();
                if (c.Kind == ChangeKind.Joined && !c.Waited && HasData()) { c.Waited = true; return; }
                Raise(changes.Dequeue());
            }
        }
        private bool HasData()
        {
            for (int i = 0; i < local.Count; i++) if (local[i].HasData) return true;
            return false;
        }

        private void Raise(Change c)
        {
            NetworkGamer g = c.Gamer;
            switch (c.Kind)
            {
                case ChangeKind.Joined:
                    Announce(g);
                    if (gamerJoined != null) gamerJoined(this, new GamerJoinedEventArgs(g));
                    break;
                case ChangeKind.Left:
                    all.Remove(g);
                    remote.Remove(g);
                    if (GamerLeft != null) GamerLeft(this, new GamerLeftEventArgs(g));
                    break;
                case ChangeKind.Started:
                    if (GameStarted != null) GameStarted(this, new GameStartedEventArgs());
                    break;
                case ChangeKind.Ended:
                    if (GameEnded != null) GameEnded(this, new GameEndedEventArgs());
                    break;
                case ChangeKind.SessionEnded:
                    Native.Log("net: the session ended");
                    if (SessionEnded != null) SessionEnded(this, new NetworkSessionEndedEventArgs(c.Reason));
                    break;
            }
        }

        public GamerCollection<NetworkGamer> AllGamers { get { return allGamers; } }
        /// <summary>
        /// On any other thread than the game's, each call first runs one frame of the game. The runtime runs a
        /// thread to its end inside Start, so a loader thread that asks until every remote player has reported
        /// would otherwise wait for ever: the reports arrive in Update. Empty there once there is nothing left
        /// to wait for, because the session is over or the game is ending.
        /// A machine that loads is silent, so a player who has kept sending for some seconds of the wait is
        /// not loading: its report came before this machine began to load, and the game has forgotten it.
        /// </summary>
        public GamerCollection<NetworkGamer> RemoteGamers
        {
            get
            {
                Thread loader = Thread.CurrentThread, game = gameThread;
                if (loader == game) return remoteGamers;
                if (disposed || FrameWhileWaiting == null) return nobody;
                if (waiter != loader) { waiter = loader; waitingSince = Native.Ticks(); }
                bool running;
                gameThread = loader;      // the frame runs on this thread
                try { running = FrameWhileWaiting(); }
                finally { gameThread = game; }
                if (!running || disposed) return nobody;
                long now = Native.Ticks();
                List<NetworkGamer> loading = new List<NetworkGamer>();
                for (int i = 0; i < remote.Count; i++)
                {
                    NetworkGamer g = remote[i];
                    bool playing = now - g.HeardLast <= LongGap && now - Math.Max(g.HeardSince, waitingSince) > LoadedAfter;
                    if (!playing) loading.Add(g);
                }
                return new GamerCollection<NetworkGamer>(loading);
            }
        }
        public GamerCollection<LocalNetworkGamer> LocalGamers { get { return localGamers; } }
        public bool IsDisposed { get { return disposed; } }
        public bool IsHost { get { return host; } }
        public bool AllowJoinInProgress { get; set; }
        public int MaxGamers { get { return maxGamers; } }
        public int PrivateGamerSlots { get; set; }
        public NetworkSessionProperties SessionProperties { get { return properties; } }
        public NetworkSessionState SessionState { get { return state; } }
        public TimeSpan SimulatedLatency { get; set; }
        public float SimulatedPacketLoss
        {
            get { return simulatedLoss; }
            set { simulatedLoss = value; NetTransport.Loss = value; }
        }
    }
}
