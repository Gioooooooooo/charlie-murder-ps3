// Quick Match through CellLink's server (FindOperation in NetworkSession.cs, the search in NetCellLink.cs; CellLink's
// docs/designs/quick-match.md). Here the tests are CellLink: they read the search, pick a host from its status file,
// write the join ticket and then the answer.
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework.Net;

namespace Microsoft.Xna.Framework
{
    internal static class QuickMatchTests
    {
        private static int ids;

        internal static void AddTo(Action<string, Action> add)
        {
            add("quickmatch_celllink_another_house", AnotherHouse);
            add("quickmatch_celllink_same_network", SameNetwork);
            add("quickmatch_celllink_nothing_open", NothingOpen);
            add("quickmatch_celllink_silent", Silent);
            add("quickmatch_celllink_late_ticket", LateTicket);
            add("quickmatch_celllink_invitation_meanwhile", InvitationMeanwhile);
            add("quickmatch_celllink_bad_answers", BadAnswers);
            add("quickmatch_celllink_fuzz", Fuzz);
            add("quickmatch_celllink_search_file", SearchFile);
            add("quickmatch_celllink_unusable_ticket", UnusableTicket);
            add("quickmatch_open_in_status", OpenInStatus);
            add("quickmatch_celllink_abandoned_search", Abandoned);
        }

        private static void Check(bool ok, string what) { Tests.Check(ok, what); }

        // ---- CellLink's side

        private static Node Machine(string name)
        {
            Node n = new Node(name);
            n.CellLink = new NetCellLink();
            n.Managed = true;
            return n;
        }
        private static string Value(string text, string name)
        {
            string found = "";
            string[] lines = text.Split('\n');
            for (int i = 1; i < lines.Length; i++)
                if (lines[i].StartsWith(name + "=")) found = found == "" ? lines[i].Substring(name.Length + 1) : "several";
            return found;
        }
        private static string Value(Node n, string name) { return Value(n.Status, name); }
        private static string AddressOf(Node n) { return "10.0.0." + (n.Ip & 255).ToString() + ":" + n.Port.ToString(); }
        private static bool Logged(string text)
        {
            for (int i = 0; i < Native.Kept.Count; i++) if (Native.Kept[i].IndexOf(text) >= 0) return true;
            return false;
        }
        private static string NewId() { return (0x5100 + ++ids).ToString("x16"); }

        /// <summary>The join ticket into a host's session, from its status file.</summary>
        private static string Ticket(string id, Node host, string relay = null, string protocol = null)
        {
            return "CELLLINK-JOIN 1\nid=" + id + "\nprotocol=" + (protocol ?? Value(host, "protocol")) + "\nsession=" + Value(host, "session") +
                "\nhostkey=" + Value(host, "hostkey") + "\ninvite=" + Value(host, "invite") + "\naddress=" + (relay == null ? AddressOf(host) : "240.0.0.1:3174") +
                "\nfrom=" + host.Name + "\n" + (relay == null ? "" : "relay=" + relay + "\n");
        }
        private static string Answer(string search, string rest) { return "CELLLINK-FOUND 1\nid=" + Value(search, "id") + "\nkind=" + Value(search, "kind") + "\n" + rest; }
        private static string GameLine(Node host, string ping = "-") { return "game=0badc0de," + Value(host, "players") + "," + Value(host, "max") + ",lobby," + ping + ",7," + host.Name + "\n"; }

        /// <summary>Waits for the search of n; after ms CellLink sends it into the session of host (ticket first, then the
        /// answer; with ticketLater >= 0 the ticket that much later) or, without a host, answers "none". Returns the search.</summary>
        private static string Serve(Node n, Node host, long ms, string relay = null, long ticketLater = -1)
        {
            Check(World.RunUntil(delegate { return n.Search != null; }, 3000), "CellLink is asked");
            string search = n.Search;
            World.Run(ms);
            if (search == null || n.Search != search) return search;
            if (host == null) { n.Found = Answer(search, "result=none\nmessage=No open Charlie Murder games right now.\n"); return search; }
            string id = NewId();
            if (ticketLater < 0) n.Ticket = Ticket(id, host, relay);
            n.Found = Answer(search, "result=joining\nticket=" + id + "\n" + GameLine(host) + "message=Joining " + host.Name + "'s game.\n");
            if (ticketLater >= 0)
            {
                World.Run(ticketLater);
                n.Ticket = Ticket(id, host, relay);
            }
            return search;
        }

        private static void Start(int seed)
        {
            World.Reset(seed);
            Native.Kept = new List<string>();
            Node.Listen();
        }
        private static Node Hosting(string name)
        {
            Node host = Machine(name);
            World.Run(100);
            host.Host();
            World.Run(1200);
            Check(Value(host, "open") == "1", "an open game says so: " + host.Status);
            return host;
        }
        private static void Wait(Node n, int state, long ms, string what)
        {
            Check(World.RunUntil(delegate { return n.State == state; }, ms), what + ", state " + n.State.ToString());
        }
        /// <summary>Milliseconds from Quick Match until n hosts because nothing was found; CellLink answers "none" after
        /// answerAfter ms, or not at all if that is negative.</summary>
        private static long UntilHosting(Node n, long answerAfter)
        {
            long from = World.Now;
            n.QuickMatch();
            if (answerAfter >= 0) Serve(n, null, answerAfter);
            Wait(n, Node.Hosting, 12000, "hosts when nothing is open");
            return (World.Now - from) / World.Ms;
        }

        // ---- the tests

        /// <summary>A guest in another house is sent into the host's game by CellLink and joins it through the relay.</summary>
        private static void AnotherHouse()
        {
            Start(900);
            Node host = Hosting("host");
            SimRelay relay = new SimRelay();
            World.Filter = delegate (Packet p) { return p.FromIp == SimRelay.Ip || p.ToIp == SimRelay.Ip; };      // nothing else crosses
            host.Ticket = Ticket(NewId(), host, relay.Add());      // CellLink lets the host into the room
            Check(World.RunUntil(delegate { return relay.Bound == 1; }, 4000), "the host is in the room");
            Node guest = Machine("guest");
            World.Run(100);
            guest.QuickMatch();
            Serve(guest, host, 3000, relay.Add());
            Wait(guest, Node.Client, 10000, "joined through the relay");
            Check(guest.Search == null, "the search file is gone");
            Check(Logged("guest: net: found 1 session(s), 1 of them from CellLink"), "the session from CellLink");
            Check(Logged("guest: celllink: Quick Match: joining, host: Joining host's game."), "the answer is logged");
            Check(guest.Invited == 0 && !Logged("guest: celllink: invited"), "the ticket was no invitation");
            World.Run(1500);
            Node[] both = { host, guest };
            Tests.CheckTogether(both, 2);
            Tests.StartTraffic(both);
            World.Run(5000);
            Tests.CheckTraffic(both);
        }

        /// <summary>CellLink picks a session that is on the same network: it is joined directly, and the ticket invites
        /// nobody, whether it comes before the answer or after it.</summary>
        private static void SameNetwork()
        {
            for (int order = 0; order < 2; order++)
            {
                Start(901 + order);
                Node host = Hosting("host");
                Node guest = Machine("guest");
                World.Run(100);
                guest.QuickMatch();
                if (order == 0)
                {
                    // the native thread happens to see the ticket first
                    Check(World.RunUntil(delegate { return guest.Search != null; }, 1000), "asked");
                    string search = guest.Search, id = NewId();
                    World.Run(2000);
                    guest.Ticket = Ticket(id, host);
                    World.Run(600);
                    Check(guest.Ticket == null && guest.Invited == 0, "the ticket is taken and held");
                    guest.Found = Answer(search, "result=joining\nticket=" + id + "\n" + GameLine(host, "12"));
                }
                else Serve(guest, host, 2500, null, 900);
                Wait(guest, Node.Client, 9000, "joined");
                Check(Logged("guest: net: found 1 session(s), 0 of them from CellLink"), "one session, the one heard on the network");
                World.Run(3000);
                Check(guest.Invited == 0 && host.Players == 2, "and no invitation: " + guest.Invited.ToString());
                Node[] both = { host, guest };
                Tests.CheckTogether(both, 2);
            }
        }

        /// <summary>CellLink has no open game: the game hosts one at once, and CellLink then sends the next player into it.</summary>
        private static void NothingOpen()
        {
            Start(903);
            Node a = Machine("a");
            World.Run(100);
            long ms = UntilHosting(a, 300);
            Check(ms < 1600, "hosts after its own search: " + ms.ToString() + " ms");
            Check(Logged("a: celllink: Quick Match: none: No open Charlie Murder games right now."), "the message is logged");
            World.Run(1200);
            Check(Value(a, "open") == "1" && Value(a, "role") == "host", "and CellLink can offer it: " + a.Status);

            World.NoBroadcast = true;      // the next player is in another network that reaches this one
            Node b = Machine("b");
            World.Run(100);
            b.QuickMatch();
            Serve(b, a, 4000);
            Wait(b, Node.Client, 8000, "joins the game that the first one hosts");
            Check(Logged("b: net: found 1 session(s), 1 of them from CellLink"), "from CellLink");
        }

        /// <summary>A search waits 7 s for CellLink, after one without an answer 3 s, until it answers again. A console that
        /// CellLink does not know does not ask.</summary>
        private static void Silent()
        {
            Start(904);
            Node a = Machine("a");
            World.Run(100);
            long first = UntilHosting(a, -1);
            Check(first >= 6900 && first < 7600, "the first search waits 7 s: " + first.ToString());
            Check(a.Search == null, "the search file is gone");
            a.Leave();
            long second = UntilHosting(a, -1);
            Check(second >= 2900 && second < 3600, "the next one 3 s: " + second.ToString());
            a.Leave();
            long third = UntilHosting(a, 2500);
            Check(third < 3000, "an answer comes: " + third.ToString());
            a.Leave();
            long fourth = UntilHosting(a, -1);
            Check(fourth >= 6900 && fourth < 7600, "then it is waited for again: " + fourth.ToString());

            Start(905);
            Node plain = Machine("plain");
            plain.Managed = false;
            World.Run(100);
            long alone = UntilHosting(plain, -1);
            Check(alone < 1600 && plain.Searches == 0, "not CellLink's: no search, no waiting: " + alone.ToString());
            Start(913);
            Node none = new Node("none");      // and without the files
            World.Run(100);
            alone = UntilHosting(none, -1);
            Check(alone < 1600 && none.Searches == 0, "no files: " + alone.ToString());
        }

        /// <summary>A ticket that comes too late joins nothing and invites nobody.</summary>
        private static void LateTicket()
        {
            Start(906);
            World.NoBroadcast = true;
            Node host = Hosting("host");
            Node guest = Machine("guest");
            World.Run(100);
            guest.QuickMatch();
            Check(World.RunUntil(delegate { return guest.Search != null; }, 1000), "asked");
            string search = guest.Search, id = NewId();
            World.Run(1000);
            guest.Found = Answer(search, "result=joining\nticket=" + id + "\n" + GameLine(host));
            Wait(guest, Node.Hosting, 8000, "gives up on the ticket and hosts");
            guest.Ticket = Ticket(id, host);
            World.Run(5000);
            Check(guest.Invited == 0 && host.Players == 1 && guest.State == Node.Hosting, "the late ticket changes nothing");
            Check(Logged("dropped the ticket of an earlier Quick Match"), "and is logged");
        }

        /// <summary>A friend's ticket that comes during a search is an invitation as soon as the search is over.</summary>
        private static void InvitationMeanwhile()
        {
            Start(907);
            World.NoBroadcast = true;
            Node friend = Hosting("friend"), other = Hosting("other");
            Node guest = Machine("guest");
            World.Run(100);
            guest.QuickMatch();
            Check(World.RunUntil(delegate { return guest.Search != null; }, 1000), "asked");
            string search = guest.Search;
            World.Run(500);
            guest.Ticket = Ticket(NewId(), friend);
            World.Run(1000);
            Check(guest.Invited == 0, "not during the search");
            string id = NewId();
            guest.Ticket = Ticket(id, other);
            World.Run(300);
            Check(guest.Invited == 0, "still not, when CellLink's own ticket has come");
            guest.Found = Answer(search, "result=joining\nticket=" + id + "\n" + GameLine(other));
            Wait(guest, Node.Client, 6000, "joins CellLink's pick");
            Check(other.Players == 2, "the pick");
            Check(World.RunUntil(delegate { return guest.Invited == 1; }, 2000), "then the friend's invitation");
            Wait(guest, Node.Client, 8000, "which the player accepts");
            World.Run(2000);
            Check(friend.Players == 2 && other.Players == 1, "in the friend's game: " + friend.Players.ToString() + " " + other.Players.ToString());
        }

        /// <summary>Answers that are not the answer change nothing.</summary>
        private static void BadAnswers()
        {
            Start(908);
            Node host = Hosting("host");
            World.NoBroadcast = true;
            Node guest = Machine("guest");
            World.Run(100);
            guest.QuickMatch();
            Check(World.RunUntil(delegate { return guest.Search != null; }, 1000), "asked");
            string search = guest.Search, id = Value(search, "id");
            string good = Answer(search, "result=joining\nticket=00000000000051ff\n" + GameLine(host));
            string[] answers = {
                good.Replace("id=" + id, "id=0123456789abcdef"),
                good.Replace("CELLLINK-FOUND 1", "CELLLINK-FOUND 2"),
                good.Replace("\nid=", "\nid=1"),
                good.Replace("\nid=", "\nid=x").Remove(good.IndexOf("\nid=") + 5, 1),
                good.Replace("id=" + id + "\n", ""),
                good + "id=" + id + "\n",
                good.Replace("result=joining", "result=maybe"),
                good.Replace("ticket=00000000000051ff\n", ""),
                good.Replace(",lobby,", ",waiting,"),
                good.Replace(",-,7,", ",0,7,"),
                good.Replace(",-,7,", ",-,x,"),
                good.Replace(",host\n", ",ho\x01st\n"),
                good.Replace(",host\n", ",h;st\n"),
                good + "message=" + new string('m', 121) + "\n",
                good + "nameless\n",
                good.Replace("kind=quick", "kind=all"),
                new string('a', 5000),
                "",
            };
            string[] reasons = { "the answer to another search", "another first line", "bad id", "bad id", "something is missing", "twice id",
                "bad result", "something is missing", "bad game", "bad game", "bad game", "not plain text", "bad game", "bad message",
                "a line without a name", "bad kind", "larger than 4096", "not plain text" };
            for (int i = 0; i < answers.Length; i++)
            {
                guest.Found = answers[i];
                World.Run(100);
                Check(guest.Found == null && guest.State == Node.Finding, "answer " + i.ToString() + " is taken and changes nothing");
                Check(Logged("ignored an answer to a search: " + reasons[i]), "and logged: " + reasons[i]);
            }
            guest.Found = Answer(search, "result=games\n" + GameLine(host) + GameLine(host, "30") + "something=else\n");
            long answered = World.Now;
            Wait(guest, Node.Hosting, 8000, "an answer without a ticket: it hosts");
            Check(Logged("guest: celllink: Quick Match: games, host") && World.Now - answered < 1000 * World.Ms, "at once");
            Check(host.Players == 1, "nobody joined");
        }

        /// <summary>Damaged answers never crash the parser.</summary>
        private static void Fuzz()
        {
            Start(909);
            string text = "CELLLINK-FOUND 1\nid=00000000000000ff\nkind=quick\nresult=joining\nticket=00000000000051ff\ngame=0badc0de,1,4,lobby,25,7,Some Player\nmessage=Joining.\n";
            Random r = new Random(909);
            int read = 0;
            for (int n = 0; n < 5000; n++)
            {
                byte[] d = new byte[text.Length];
                for (int i = 0; i < text.Length; i++) d[i] = (byte)text[i];
                int length = text.Length;
                int changes = 1 + r.Next(3);
                for (int c = 0; c < changes; c++)
                {
                    int at = r.Next(length);
                    int how = r.Next(4);
                    if (how == 0) d[at] = (byte)r.Next(256);
                    else if (how == 1) d[at] = (byte)",=\n-0f "[r.Next(7)];
                    else if (how == 2) length = at;
                    else d[at] = (byte)(d[at] ^ 0x20);
                }
                string problem;
                NetFound f = NetFound.Read(d, length, 0xff, out problem);
                if (f == null) { Check(problem != null, "a reason"); continue; }
                read++;
                Check(f.Result == "games" || f.Result == "none" || f.Result == "error" || (f.Result == "joining" && f.Ticket != 0), "a result: " + f.Result);
                Check(f.Ping >= 0 && f.Ping <= 9999 && f.Message.Length <= 120, "values in range");
            }
            Check(read > 200, "some survive: " + read.ToString());
            string problem2;
            byte[] b = new byte[text.Length];
            for (int i = 0; i < text.Length; i++) b[i] = (byte)text[i];
            NetFound whole = NetFound.Read(b, b.Length, 0xff, out problem2);
            Check(whole != null && whole.Ticket == 0x51ff && whole.Ping == 25 && whole.Host == "Some Player" && whole.Games == 1 && whole.Message == "Joining.", "the example is read: " + problem2);
        }

        /// <summary>What the search file says, and when it exists.</summary>
        private static void SearchFile()
        {
            Start(910);
            Node a = Machine("a");
            World.Run(100);
            a.QuickMatch();
            string s = a.Search;
            Check(s != null && s.StartsWith("CELLLINK-SEARCH 1\nid="), "written at once: " + s);
            Check(Value(s, "id").Length == 16 && Value(s, "kind") == "quick" && Value(s, "max") == "1" && Value(s, "title") == "58410b83", "its lines: " + s);
            Check(Value(a, "state") == "menu", "while the status says menu");
            Wait(a, Node.Hosting, 9000, "hosts");
            Check(a.Search == null, "deleted when the search is over");
            a.Leave();
            a.QuickMatch();
            Check(a.Search != null && Value(a.Search, "id") != Value(s, "id"), "each search has its own id");
            a.Found = Answer(s, "result=none\n");
            World.Run(200);
            Check(Logged("ignored an answer to a search: the answer to another search"), "an answer to the last one is not taken for this one");
        }

        /// <summary>CellLink's ticket can still be unusable: of another version, or with a relay that cannot be used. The join
        /// fails, as with a session that is gone.</summary>
        private static void UnusableTicket()
        {
            Start(911);
            World.NoBroadcast = true;
            Node host = Hosting("host");
            Node guest = Machine("guest");
            World.Run(100);
            guest.QuickMatch();
            Check(World.RunUntil(delegate { return guest.Search != null; }, 1000), "asked");
            string id = NewId();
            guest.Ticket = Ticket(id, host, "not a relay");
            guest.Found = Answer(guest.Search, "result=joining\nticket=" + id + "\n" + GameLine(host));
            Wait(guest, Node.Failed, 9000, "the join fails");
            Check(Logged("the relay to this session cannot be used"), "and says why");

            guest.QuickMatch();
            Check(World.RunUntil(delegate { return guest.Search != null; }, 1000), "asked again");
            id = NewId();
            guest.Ticket = Ticket(id, host, null, "CMN9");
            guest.Found = Answer(guest.Search, "result=joining\nticket=" + id + "\n" + GameLine(host));
            Wait(guest, Node.Hosting, 9000, "another version: nothing to join, so it hosts");
            Check(Logged("has another version of the game (CMN9"), "and says why");
            Check(host.Players == 1 && guest.Invited == 0, "nobody joined, nobody was invited");
        }

        /// <summary>A search that the game never finishes ends by itself, and holds back no invitation for long.</summary>
        private static void Abandoned()
        {
            Start(914);
            Node friend = Hosting("friend");
            World.NoBroadcast = true;
            Node guest = Machine("guest");
            World.Run(100);
            guest.QuickMatch();
            Check(World.RunUntil(delegate { return guest.Search != null; }, 1000), "asked");
            guest.State = Node.Idle;      // the game stops asking whether the search is done
            World.Run(3000);
            guest.Ticket = Ticket(NewId(), friend);
            World.Run(5000);
            Check(guest.Invited == 0, "held while the search may still want it");
            Check(World.RunUntil(delegate { return guest.Invited == 1; }, 15000), "an invitation after 20 s");
            Check(guest.Search == null, "and the search file is gone");
            Wait(guest, Node.Client, 8000, "joins the friend");
        }

        /// <summary>CellLink offers only games whose status says open=1: not private ones, nor full ones.</summary>
        private static void OpenInStatus()
        {
            Start(912);
            Node p = Machine("p");
            World.Run(100);
            p.Host();
            p.Session.PrivateGamerSlots = 3;
            World.Run(1200);
            Check(Value(p, "open") == "0", "a private game: " + p.Status);
            Node host = Hosting("host");
            p.Leave();
            Node[] guests = { Machine("g1"), Machine("g2"), Machine("g3") };
            World.Run(100);
            for (int i = 0; i < guests.Length; i++)
            {
                guests[i].QuickMatch();
                Serve(guests[i], host, 300);
                Wait(guests[i], Node.Client, 9000, "joins");
            }
            World.Run(1200);
            Check(host.Players == 4 && Value(host, "open") == "0", "a full game: " + host.Status);
            guests[2].Leave();
            World.Run(2500);
            Check(host.Players == 3 && Value(host, "open") == "1", "open again when a place is free: " + host.Status);
        }
    }
}
