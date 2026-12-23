// A simulated LAN for the netplay tests: every machine is a Node with its own address, receive
// buffer and game loop, time is virtual, and the network can lose, duplicate, delay and reorder
// packets. The XNA layer's sources are compiled unchanged against this file's Native class, which
// stands in for xna/native/xna_net.c. Everything is seeded, so a failure repeats exactly.
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework.GamerServices;
using Microsoft.Xna.Framework.Net;
using Cil2C.Runtime;

namespace Microsoft.Xna.Framework
{
    public enum PlayerIndex { One = 0, Two = 1, Three = 2, Four = 3 }

    internal static class Native
    {
        private static Node node;
        /// <summary>The machine whose code is running. Each has the relay connection that a program has.</summary>
        internal static Node Node
        {
            get { return node; }
            set
            {
                if (node != null) node.Relay = NetRelay.link;
                node = value;
                NetRelay.link = node == null ? null : node.Relay;
            }
        }
        // a real socket on 127.0.0.1 for each machine (live_udp.c), for the test with the real relay
        [RuntimeImport("live_udp_open")] internal static extern int LiveOpen();      // the port, 0 = no
        [RuntimeImport("live_udp_send")] internal static extern void LiveSend(int from, uint ip, int port, byte[] data, int length);
        [RuntimeImport("live_udp_receive")] internal static extern int LiveReceive(int at, byte[] buffer, out uint ip, out int port);
        [RuntimeImport("live_sleep")] internal static extern void LiveSleep(int ms);
        internal static int LogLines;
        internal static bool Verbose;
        internal static List<string> Kept;      // what was logged, for a test that looks at it
        internal static long Ticks() { return World.Now; }
        internal static void NetWait(int us) { World.Now += us * 10L; }
        internal static void SleepMicroseconds(int us) { NetWait(us); }     // what older revisions call (run_tests.py --source)
        internal static void Log(string message)
        {
            LogLines++;
            if (Kept != null) Kept.Add((Node == null ? "" : Node.Name + ": ") + message);
            if (Verbose) Console.WriteLine("    [" + (World.Now / 10000).ToString() + " ms] " + (Node == null ? "" : Node.Name + ": ") + message);
        }
        internal static int NetOpen() { return 1; }
        internal static int NetPort() { return Node.Port; }
        internal static int NetRandom(byte[] buffer)
        {
            if (World.NoRandom) return 0;
            if (World.FixedRandom != null) { Array.Copy(World.FixedRandom, buffer, buffer.Length); return 1; }
            for (int i = 0; i < buffer.Length; i++) buffer[i] = (byte)World.SystemRandom.Next(256);
            return 1;
        }
        internal static int NetInstallKey(byte[] key) { Array.Copy(Node.InstallKey, key, 32); return 1; }
        // one folder for each machine; the thread that a real program has for this is tested by test_celllink.c
        internal static void CellLinkStatus(byte[] text, int length)
        {
            Node.Status = "";
            for (int i = 0; i < length; i++) Node.Status += (char)text[i];
            Node.StatusWritten.Add(World.Now);
        }
        internal static void CellLinkClose(byte[] text, int length) { CellLinkStatus(text, length); }
        internal static int CellLinkTicket(byte[] text)
        {
            if (Node.Ticket == null) return 0;
            int n = Math.Min(Node.Ticket.Length, text.Length);
            for (int i = 0; i < n; i++) text[i] = (byte)Node.Ticket[i];
            Node.Ticket = null;
            return n;
        }
        // a search exists from CellLinkSearch until it is called with 0; meanwhile an answer can be taken
        internal static void CellLinkSearch(byte[] text, int length)
        {
            Node.Found = null;
            Node.Search = null;
            if (length == 0) return;
            Node.Search = "";
            for (int i = 0; i < length; i++) Node.Search += (char)text[i];
            Node.Searches++;
        }
        internal static int CellLinkFound(byte[] text)
        {
            if (Node.Search == null || Node.Found == null) return 0;
            int n = Math.Min(Node.Found.Length, text.Length);
            for (int i = 0; i < n; i++) text[i] = (byte)Node.Found[i];
            Node.Found = null;
            if (n == 0) { text[0] = 0; n = 1; }      // as xna_celllink.c hands over an empty file
            return n;
        }
        internal static int CellLinkManaged() { return Node.Managed ? 1 : 0; }
        internal static string NetPlayerName() { return "Player"; }
        internal static void NetSend(uint ip, int port, byte[] data, int length) 
        {
            if (World.Live) LiveSend(Node.Port, ip, port, data, length);
            else World.Send(Node.Ip, Node.Port, ip, port, data, length);
        }
        internal static void NetBroadcast(byte[] data, int length)
        {
            if (World.NoBroadcast) return;
            for (int i = 0; i < World.Nodes.Count && !World.Live; i++) World.Send(Node.Ip, Node.Port, World.Nodes[i].Ip, World.Nodes[i].Port, data, length);
        }
        internal static int NetReceive(byte[] buffer, out uint ip, out int port)
        {
            ip = 0;
            port = 0;
            if (World.Live) return LiveReceive(Node.Port, buffer, out ip, out port);
            if (Node.Flood != null)
            {
                // packets arrive as fast as they are read
                if (++Node.FloodReads > 200000) throw new Exception("the receive loop never ends under a flood");
                ip = 0x0A0000FE;
                port = 5555;
                Array.Copy(Node.Flood, buffer, Node.Flood.Length);
                return Node.Flood.Length;
            }
            if (Node.Inbox.Count == 0) return 0;
            Packet p = Node.Inbox.Dequeue();
            Node.InboxBytes -= p.Data.Length;
            ip = p.FromIp;
            port = p.FromPort;
            int n = Math.Min(p.Data.Length, buffer.Length);
            Array.Copy(p.Data, buffer, n);
            return n;
        }
    }

    internal sealed class Packet
    {
        internal uint FromIp, ToIp;
        internal int FromPort, ToPort;
        internal byte[] Data;
        internal long Due;
    }

    internal static class World
    {
        internal const long Ms = 10000, Frame = 166667;
        internal static long Now;
        internal static List<Node> Nodes;
        internal static List<Packet> Flying;
        internal static Random Random, SystemRandom;
        internal static int Loss, Duplicate, MaxDelayMs;      // percent, percent, milliseconds
        internal static int ReceiveBuffer;                    // bytes; a full buffer drops what arrives
        internal static int BytesSent, PacketsSent;
        internal static bool NoRandom;                         // the system's generator fails
        internal static byte[] FixedRandom;                    // what the generator gives
        internal static SimRelay Relay;                        // RelayTests.cs
        internal static bool Live;                             // real sockets and real time
        internal static Func<Packet, bool> Filter;             // false = drop
        internal static bool NoBroadcast;                      // the machines are in different networks, but can reach each other

        internal static void Reset(int seed)
        {
            Now = 1000 * Ms + seed * 12345L;
            Nodes = new List<Node>();
            Flying = new List<Packet>();
            Random = new Random(seed);
            SystemRandom = new Random(seed + 1000000);
            Loss = Duplicate = MaxDelayMs = 0;
            ReceiveBuffer = 65536;
            BytesSent = PacketsSent = 0;
            Filter = null;
            NoRandom = Live = NoBroadcast = false;
            FixedRandom = null;
            Relay = null;
            Native.Node = null;
            NetworkSession.InviteAccepted -= Node.OnInvited;
            NetworkSession.current = null;
            NetRules.Enabled = false;      // these machines do not speak the game's language; RulesTests.cs does
        }

        internal static void Send(uint fromIp, int fromPort, uint toIp, int toPort, byte[] data, int length)
        {
            BytesSent += length;
            PacketsSent++;
            int copies = 1;
            if (Loss > 0 && Random.Next(100) < Loss) copies = 0;
            else if (Duplicate > 0 && Random.Next(100) < Duplicate) copies = 2;
            for (int i = 0; i < copies; i++)
            {
                Packet p = new Packet();
                p.FromIp = fromIp;
                p.FromPort = fromPort;
                p.ToIp = toIp;
                p.ToPort = toPort;
                p.Data = new byte[length];
                Array.Copy(data, p.Data, length);
                p.Due = Now + (MaxDelayMs > 0 ? Random.Next(MaxDelayMs * 10) * (Ms / 10) : 0);
                if (Filter == null || Filter(p)) Flying.Add(p);
            }
        }

        internal static void Step()
        {
            Now += Frame;
            if (Live) Native.LiveSleep(10);
            int kept = 0;
            for (int i = 0; i < Flying.Count; i++)
            {
                Packet p = Flying[i];
                if (p.Due > Now) { Flying[kept++] = p; continue; }
                if (Relay != null && p.ToIp == SimRelay.Ip && p.ToPort == SimRelay.Port) { Relay.Receive(p); continue; }
                for (int n = 0; n < Nodes.Count; n++)
                {
                    Node to = Nodes[n];
                    if (!to.Alive || to.Ip != p.ToIp || to.Port != p.ToPort) continue;
                    if (to.InboxBytes + p.Data.Length > ReceiveBuffer) { to.Overflowed++; continue; }
                    to.Inbox.Enqueue(p);
                    to.InboxBytes += p.Data.Length;
                }
            }
            Flying.RemoveRange(kept, Flying.Count - kept);
            for (int n = 0; n < Nodes.Count; n++)
            {
                Node node = Nodes[n];
                if (!node.Alive || Now < node.StalledUntil) continue;
                Native.Node = node;
                node.RunFrame();
                Native.Node = null;
            }
        }

        internal static void Run(long ms)
        {
            long end = Now + ms * Ms;
            while (Now < end) Step();
        }
        internal static bool RunUntil(Func<bool> condition, long ms)
        {
            long end = Now + ms * Ms;
            while (Now < end) { if (condition()) return true; Step(); }
            return condition();
        }
    }

    /// <summary>What one machine has received from one player.</summary>
    internal sealed class Heard
    {
        internal int Reliable, Unreliable;
    }

    /// <summary>One machine. Its steps and delays are those of a game with a Quick Match button.</summary>
    internal sealed class Node
    {
        internal const int Idle = 0, Finding = 1, Probing = 2, Joining = 3, Hosting = 4, Client = 5, Ended = 6, Failed = 7, JoiningInvited = 8;
        internal readonly string Name;
        internal uint Ip;
        internal int Port = 3174;
        internal bool Alive = true;
        internal long StalledUntil;
        internal readonly Queue<Packet> Inbox = new Queue<Packet>();
        internal int InboxBytes, Overflowed;
        internal byte[] Flood;
        internal int FloodReads;
        internal readonly byte[] InstallKey = new byte[32];      // on its disk
        internal NetRelayLink Relay;                             // NetRelay's, while this machine's code runs
        internal byte[] Room;                                    // the key of a private game
        internal NetCellLink CellLink;                           // null: without the files
        internal string Ticket, Status = "";                     // celllink_join.txt and celllink_status.txt
        internal string Search, Found;                           // celllink_search.txt and celllink_found.txt
        internal int Searches;
        internal bool Managed;                                   // CellLink has written this console's identity
        internal readonly List<long> StatusWritten = new List<long>();
        internal int Invited;                                    // InviteAccepted events
        internal bool Asked, SaysNo;                             // the game's question whether to leave this session
        private long joinInvitedAt;

        internal NetworkSession Session;
        internal int State;
        internal bool Traffic, TrafficReliableOnly;
        internal bool Late;           // it joined while the others were talking, so their first message is not number 1
        internal int SentReliable, SentUnreliable, Joined, Left, ReliableWhenLastJoined, MaxPayload = 300;
        internal readonly Dictionary<int, Heard> From = new Dictionary<int, Heard>();
        internal string Error = "";
        internal int Recovered;       // exceptions of the game after which it went on
        internal bool Broken;         // the game throws in every frame, as with bad values it has stored
        private readonly int[] table = new int[4];
        internal NetworkSessionEndReason EndReason;
        private IAsyncResult operation;
        internal AvailableNetworkSessionCollection available;
        private long probing;
        private int frame;
        private readonly PacketReader reader = new PacketReader();
        private readonly PacketWriter writer = new PacketWriter();
        internal Action<Node> Game;        // a test's own game: it reads and sends in every frame

        internal Node(string name)
        {
            Name = name;
            Ip = 0x0A000001u + (uint)World.Nodes.Count;
            for (int i = 0; i < 32; i++) InstallKey[i] = (byte)World.SystemRandom.Next(256);
            World.Nodes.Add(this);
        }

        internal static NetworkSessionProperties Properties()
        {
            NetworkSessionProperties p = new NetworkSessionProperties();
            p[0] = 17;
            p[1] = 1;
            return p;
        }
        private List<SignedInGamer> Gamers()
        {
            List<SignedInGamer> l = new List<SignedInGamer>();
            l.Add(new SignedInGamer(Name, PlayerIndex.One));
            return l;
        }

        internal bool InSession { get { return State == Hosting || State == Client; } }
        internal int Players { get { return Session == null ? 0 : Session.AllGamers.Count; } }

        internal void QuickMatch()
        {
            Native.Node = this;
            Leave();
            NetCrypto.SetRoomKey(Room);
            NetCellLink.Current = CellLink;
            operation = NetworkSession.BeginFind(NetworkSessionType.PlayerMatch, Gamers(), Properties(), null, null);
            State = Finding;
            Native.Node = null;
        }
        /// <summary>The game has loaded and subscribes. All simulated machines share this one event.</summary>
        internal static void Listen() { NetworkSession.InviteAccepted += OnInvited; }
        internal static void OnInvited(object sender, InviteAcceptedEventArgs e)
        {
            Native.Node.Invited++;
            Native.Node.joinInvitedAt = World.Now + 2000 * World.Ms;      // as the game does
        }
        private void AnswerInvitation()
        {
            joinInvitedAt = 0;
            if (InSession)
            {
                Asked = true;
                if (SaysNo) return;
            }
            Leave();
            operation = NetworkSession.BeginJoinInvited(Gamers(), null, null);
            State = JoiningInvited;
        }
        /// <summary>The program ends, as Game.Run does it.</summary>
        internal void Quit()
        {
            Leave();
            Native.Node = this;
            CellLink.Close();
            Native.Node = null;
            Alive = false;
        }
        /// <summary>What the game does with a join ticket; `relay` is null or the ticket's value.</summary>
        internal void JoinTicket(NetHosting host, string relay, bool invited = true)
        {
            Native.Node = this;
            Leave();
            if (relay != null && !NetRelay.Use(relay, host.Session)) Fail("the relay value is refused");
            AvailableNetworkSession s = new AvailableNetworkSession();
            s.Ip = NetRelay.AddressOf(1);
            s.Port = NetRelay.Port;
            s.SessionId = host.Session;
            s.SessionKey = host.SessionKey;
            s.Room = invited ? host.Invite : NetCrypto.NoKey;
            s.Properties = Properties();
            s.Joining = Gamers();
            operation = NetworkSession.BeginJoin(s, null, null);
            State = Joining;
            Native.Node = null;
        }
        /// <summary>The host's own ticket: it only enters the room.</summary>
        internal void EnterRelay(string relay)
        {
            Native.Node = this;
            if (!NetRelay.Use(relay, Session.hosting.Session)) Fail("the relay value is refused");
            Native.Node = null;
        }
        internal void Host()
        {
            Node before = Native.Node;
            Native.Node = this;
            Leave();
            NetCrypto.SetRoomKey(Room);
            Enter(NetworkSession.EndCreate(NetworkSession.BeginCreate(NetworkSessionType.PlayerMatch, Gamers(), 4, 0, Properties(), null, null)), Hosting);
            Session.AllowJoinInProgress = false;
            Native.Node = before;
        }
        /// <summary>The player quits to the menu.</summary>
        internal void Leave()
        {
            Node before = Native.Node;
            Native.Node = this;
            if (Session != null && !Session.IsDisposed) Session.Dispose();
            State = Idle;
            Native.Node = before;
        }
        /// <summary>The program dies without a word; a restarted one has the same address.</summary>
        internal void Crash()
        {
            Alive = false;
            Session = null;
            Relay = null;
            State = Idle;
            Inbox.Clear();
            InboxBytes = 0;
        }
        internal void Restart()
        {
            Alive = true;
            From.Clear();
            Traffic = false;
            SentReliable = SentUnreliable = Joined = Left = 0;
        }
        internal void StartGame() { Native.Node = this; Session.StartGame(); Native.Node = null; }
        internal void Stall(long ms) { StalledUntil = World.Now + ms * World.Ms; }

        private void Enter(NetworkSession s, int state)
        {
            Session = s;
            State = state;
            s.GamerJoined += OnJoined;
            s.GamerLeft += OnLeft;
            s.SessionEnded += OnEnded;
        }
        private void OnJoined(object sender, GamerJoinedEventArgs e)
        {
            Joined++;
            ReliableWhenLastJoined = 0;
            foreach (KeyValuePair<int, Heard> h in From) ReliableWhenLastJoined = Math.Max(ReliableWhenLastJoined, h.Value.Reliable);
        }
        private void OnLeft(object sender, GamerLeftEventArgs e) { Left++; From.Remove(e.Gamer.Id); }
        private void OnEnded(object sender, NetworkSessionEndedEventArgs e)
        {
            EndReason = e.EndReason;
            Session.Dispose();
            State = Ended;
        }

        /// <summary>As the game chooses: the shortest time, the first of equal ones (it compares only the milliseconds).</summary>
        internal static int Best(AvailableNetworkSessionCollection l)
        {
            int best = 0;
            for (int i = 1; i < l.Count; i++)
                if (l[i].QualityOfService.AverageRoundtripTime.Milliseconds < l[best].QualityOfService.AverageRoundtripTime.Milliseconds) best = i;
            return best;
        }

        internal void RunFrame()
        {
            frame++;
            if (CellLink != null)
            {
                NetCellLink.Current = CellLink;
                NetworkSession.current = Session;
                CellLink.Update();
                if (joinInvitedAt != 0 && World.Now >= joinInvitedAt) AnswerInvitation();
            }
            switch (State)
            {
                case Finding:
                    if (!operation.IsCompleted) break;
                    available = NetworkSession.EndFind(operation);
                    if (available.Count == 0) { Host(); break; }
                    State = Probing;
                    probing = World.Now;
                    break;
                case Probing:
                    if (World.Now - probing <= 1000 * World.Ms) break;
                    operation = NetworkSession.BeginJoin(available[Best(available)], null, null);
                    State = Joining;
                    break;
                case Joining:
                    if (!operation.IsCompleted) break;
                    try { Enter(NetworkSession.EndJoin(operation), Client); }
                    catch (NetworkException) { State = Failed; }
                    break;
                case JoiningInvited:
                    if (!operation.IsCompleted) break;
                    try { Enter(NetworkSession.EndJoinInvited(operation), Client); }
                    catch (NetworkException) { State = Failed; }
                    break;
            }
            if (Session == null || Session.IsDisposed) return;
            try { Session.Update(); }
            catch (Exception e) { Fail("Update threw " + e.Message); }
            if (!InSession) return;
            // the game's own part of the frame, as Game.Run calls it; a real program has one session only
            NetworkSession.current = Session;
            try { Receive(); }
            catch (Exception e) { if (NetworkSession.Recover(e)) Recovered++; else Fail("the game ended: " + e.Message); }
            if (Traffic) SendTraffic();
            if (Game != null) Game(this);
        }
        /// <summary>A message that the game answers with an exception it does not catch.</summary>
        internal void SendBadIndex(int index)
        {
            Native.Node = this;
            writer.Write((byte)3);
            writer.Write(index);
            Session.LocalGamers[0].SendData(writer, SendDataOptions.ReliableInOrder);
            Native.Node = null;
        }

        private void Fail(string what) { if (Error.Length == 0) Error = Name + ": " + what; }

        private void SendTraffic()
        {
            LocalNetworkGamer me = Session.LocalGamers[0];
            if (!TrafficReliableOnly)
            {
                writer.Write((byte)2);
                writer.Write(++SentUnreliable);
                writer.Write(new byte[World.Random.Next(MaxPayload)]);
                me.SendData(writer, SendDataOptions.None);
            }
            if (frame % 3 == 0) SendReliable(World.Random.Next(20) == 0 ? 3000 : World.Random.Next(MaxPayload));
        }
        internal void SendReliable(int size)
        {
            Node before = Native.Node;
            Native.Node = this;
            byte[] body = new byte[size];
            SentReliable++;
            for (int i = 0; i < size; i++) body[i] = (byte)(SentReliable + i * 7);
            writer.Write((byte)1);
            writer.Write(SentReliable);
            writer.Write(body);
            Session.LocalGamers[0].SendData(writer, SendDataOptions.ReliableInOrder);
            Native.Node = before;
        }

        private void Receive()
        {
            if (Game != null) return;      // it reads for itself
            LocalNetworkGamer me = Session.LocalGamers[0];
            while (me.IsDataAvailable)
            {
                NetworkGamer sender;
                me.ReceiveData(reader, out sender);
                Heard h;
                if (!From.TryGetValue(sender.Id, out h)) { h = new Heard(); From.Add(sender.Id, h); }
                if (reader.Length < 5) continue;
                byte kind = reader.ReadByte();
                int number = reader.ReadInt32();
                if (kind == 1)
                {
                    if (Late && h.Reliable == 0) h.Reliable = number - 1;
                    if (number != h.Reliable + 1) Fail("reliable message " + number.ToString() + " of " + sender.Gamertag + " came after " + h.Reliable.ToString());
                    h.Reliable = number;
                    byte[] body = reader.ReadBytes(reader.Length - 5);
                    for (int i = 0; i < body.Length; i++)
                        if (body[i] != (byte)(number + i * 7)) { Fail("reliable message " + number.ToString() + " is damaged"); break; }
                }
                else if (kind == 2)
                {
                    if (number <= h.Unreliable) Fail("unreliable message " + number.ToString() + " came after " + h.Unreliable.ToString());
                    h.Unreliable = number;
                }
                else if (kind == 3 && !sender.IsLocal) table[number]++;
            }
            if (Broken) table[table.Length]++;
        }

        internal Heard HeardFrom(Node other)
        {
            for (int i = 0; Session != null && i < Session.AllGamers.Count; i++)
            {
                Heard h;
                if (Session.AllGamers[i].Gamertag == other.Name && From.TryGetValue(Session.AllGamers[i].Id, out h)) return h;
            }
            return new Heard();
        }
    }
}
