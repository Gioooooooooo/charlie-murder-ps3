// Tickets and the status file (xna/Xna/NetCellLink.cs). Here the tests are CellLink: they read a host's
// status file and write the ticket from it.
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework.GamerServices;
using Microsoft.Xna.Framework.Net;

namespace Microsoft.Xna.Framework
{
    internal static class JoinTests
    {
        /// <summary>For run_tests.py --mutations only: the key that a careless client would have heard on the network.</summary>
        internal static byte[] HeardKey;
        private static int ids;

        internal static void AddTo(Action<string, Action> add)
        {
            add("ticket_at_startup", AtStartup);
            add("ticket_from_the_menu", FromMenu);
            add("ticket_during_a_session", DuringSession);
            add("ticket_on_a_bad_network", BadNetwork);
            add("ticket_malformed", Malformed);
            add("ticket_fuzz", Fuzz);
            add("ticket_repeated", Repeated);
            add("ticket_newer_replaces_older", Newer);
            add("ticket_of_a_dead_session", DeadSession);
            add("ticket_of_a_full_or_started_session", FullSession);
            add("ticket_of_another_version", OtherVersion);
            add("ticket_into_a_private_game", PrivateGame);
            add("ticket_into_a_room", IntoRoom);
            add("ticket_private_slots_stay_private", PrivateSlots);
            add("ticket_impostor_with_another_key", Impostor);
            add("ticket_wrong_invite_secret", WrongInvite);
            add("ticket_join_copied_or_taken_back", Replay);
            add("ticket_secrets_are_wiped", Wiped);
            add("ticket_with_a_relay", Relay);
            add("ticket_through_a_relay", ThroughRelay);
            add("status_contents", StatusContents);
            add("status_beat", StatusBeat);
        }

        private static void Check(bool ok, string what) { Tests.Check(ok, what); }

        // ---- CellLink's side

        private static Node Machine(string name)
        {
            Node n = new Node(name);
            n.CellLink = new NetCellLink();
            return n;
        }
        private static string[] Lines(string text)
        {
            List<string> l = new List<string>();
            int start = 0;
            for (int i = 0; i < text.Length; i++) if (text[i] == '\n') { l.Add(text.Substring(start, i - start)); start = i + 1; }
            if (start < text.Length) l.Add(text.Substring(start));
            return l.ToArray();
        }
        private static List<string> Values(string text, string name)
        {
            List<string> l = new List<string>();
            string[] lines = Lines(text);
            for (int i = 1; i < lines.Length; i++) if (lines[i].StartsWith(name + "=")) l.Add(lines[i].Substring(name.Length + 1));
            return l;
        }
        private static string Value(string text, string name)
        {
            List<string> l = Values(text, name);
            return l.Count == 1 ? l[0] : l.Count == 0 ? "" : "several";
        }
        private static string Value(Node n, string name) { return Value(n.Status, name); }
        private static bool Has(string text, string part) { return text.IndexOf(part) >= 0; }
        private static string AddressOf(Node n) { return "10.0.0." + (n.Ip & 255).ToString() + ":" + n.Port.ToString(); }
        private static string NewId() { return (++ids).ToString("x16"); }
        private static string Ticket(Node host)
        {
            return "CELLLINK-JOIN 1\nid=" + NewId() + "\nprotocol=" + Value(host, "protocol") + "\nsession=" + Value(host, "session") + "\nhostkey=" + Value(host, "hostkey") +
                "\ninvite=" + Value(host, "invite") + "\naddress=" + AddressOf(host) + "\nfrom=" + host.Name + "\n";
        }
        /// <summary>The ticket with another value in one line, or without the line.</summary>
        private static string With(string ticket, string name, string value)
        {
            string[] lines = Lines(ticket);
            string s = "";
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].StartsWith(name + "=")) s += lines[i] + "\n";
                else if (value != null) s += name + "=" + value + "\n";
            }
            return s;
        }
        private static string Shown(string ticket) { return string.Join("|", Lines(ticket)); }
        private static string Hex(int bytes)
        {
            string s = "";
            for (int i = 0; i < bytes; i++) s += (World.Random.Next(255) + 1).ToString("x2");
            return s;
        }
        private static string Plain(byte[] b)
        {
            string s = "";
            for (int i = 0; i < b.Length; i++) s += b[i].ToString("x2");
            return s;
        }
        private static string RelayLine() { return "relay=203.0.113.7:4000," + Hex(16) + "," + Hex(32) + "\n"; }
        private static string Relayed(Node host) { return With(Ticket(host), "address", "240.0.0.1:3174"); }
        private static bool Logged(string text)
        {
            for (int i = 0; i < Native.Kept.Count; i++) if (Has(Native.Kept[i], text)) return true;
            return false;
        }

        /// <summary>A host whose status file is written, and everything that the machines log is kept.</summary>
        private static Node Hosting(int seed, int privateSlots = 0)
        {
            World.Reset(seed);
            Native.Kept = new List<string>();
            Node.Listen();
            Node host = Machine("host");
            host.Host();
            host.Session.PrivateGamerSlots = privateSlots;
            World.Run(100);
            return host;
        }
        private static void Wait(Node n, int state, long ms, string what)
        {
            Check(World.RunUntil(delegate { return n.State == state; }, ms), what + ", state " + n.State.ToString());
        }

        // ---- joining

        private static void AtStartup()
        {
            World.Reset(700);
            Node host = Machine("host");
            host.Host();
            World.Run(100);
            Node c = Machine("c");
            c.Ticket = Ticket(host);
            World.Run(5000);
            Check(c.Ticket == null && c.Invited == 0 && c.State == Node.Idle, "the ticket is taken at once, and waits while the game loads");
            Node.Listen();
            World.Run(100);
            Check(c.Invited == 1, "then it is an invitation");
            Wait(c, Node.Client, 4000, "joined");
            World.Run(500);
            Node[] both = { host, c };
            Tests.CheckTogether(both, 2);
            host.StartGame();
            Tests.StartTraffic(both);
            World.Run(5000);
            Tests.CheckTraffic(both);
            Check(c.Invited == 1 && c.Session.SessionState == NetworkSessionState.Playing, "one invitation, and the game starts");
        }

        private static void FromMenu()
        {
            Node host = Hosting(701);
            Node c = Machine("c");
            World.Run(3000);
            c.Ticket = Ticket(host);
            Wait(c, Node.Client, 5000, "joined");
            World.Run(500);
            Tests.CheckTogether(new Node[] { host, c }, 2);
            // also while a search is going on, which is then given up
            Node d = Machine("d");
            d.QuickMatch();
            World.Run(50);
            d.Ticket = Ticket(host);
            World.Run(6000);
            Tests.CheckTogether(new Node[] { host, c, d }, 3);
        }

        private static void DuringSession()
        {
            for (int hosts = 0; hosts < 2; hosts++)
            {
                Node host = Hosting(702 + hosts, 3);      // private, so nobody finds it
                Node a = Machine("a"), b = Machine("b");
                a.Host();
                World.Run(100);
                b.Ticket = Ticket(a);
                Wait(b, Node.Client, 5000, "b joins a");
                World.Run(1500);
                Node c = hosts == 0 ? b : a, other = hosts == 0 ? a : b;
                c.SaysNo = true;
                c.Ticket = Ticket(host);
                World.Run(4000);
                Check(c.Asked && c.InSession && other.Players == 2, "the player says no and stays");
                c.SaysNo = false;
                c.Ticket = Ticket(host);
                World.Run(5000);
                Tests.CheckTogether(new Node[] { host, c }, 2);
                Check(hosts == 0 ? other.InSession && other.Players == 1 : other.State == Node.Ended, "and the others see him leave");
                c.Ticket = Ticket(host);
                int before = c.Invited;
                World.Run(4000);
                Check(c.Invited == before && c.State == Node.Client, "a ticket into the session that he is in does nothing");
                Tests.CheckTogether(new Node[] { host, c }, 2);
            }
        }

        private static void BadNetwork()
        {
            int failed = 0;
            for (int seed = 1; seed <= 30; seed++)
            {
                Node host = Hosting(seed, 3);
                World.Loss = 15;
                World.Duplicate = 20;
                World.MaxDelayMs = 80;
                Node b = Machine("b"), c = Machine("c");
                b.Ticket = Ticket(host);
                c.Ticket = Ticket(host);
                World.Run(12000);
                if (b.State != Node.Client || c.State != Node.Client || host.Players != 3) failed++;
            }
            Check(failed == 0, failed.ToString() + " of 30 joins failed at 15% loss");
        }

        // ---- files that are no tickets

        private static void Malformed()
        {
            Node host = Hosting(710);
            Node c = Machine("c");
            string good = Ticket(host);
            string key = Value(host, "hostkey");
            List<string> bad = new List<string>();
            bad.Add("\n");
            bad.Add("CELLLINK-JOIN 1");
            bad.Add("CELLLINK-JOIN 1\n");
            bad.Add(good.Replace("JOIN 1", "JOIN 2"));
            bad.Add(" " + good);
            bad.Add(good.Replace("\n", "\r\n"));
            bad.Add(good + "\n");                                   // an empty line has no name
            bad.Add(good + "nothing\n");
            bad.Add(good + "=1\n");
            bad.Add(good + "note=" + (char)0xE9 + "\n");
            bad.Add(good + "note=" + (char)0 + "\n");
            bad.Add(good + "note=" + new string('x', 2048) + "\n");
            string[] names = { "id", "protocol", "session", "hostkey", "invite", "address", "from" };
            for (int i = 0; i < names.Length; i++)
            {
                string v = Value(good, names[i]);
                bad.Add(With(good, names[i], null));
                bad.Add(With(good, names[i], ""));
                bad.Add(good + names[i] + "=" + v + "\n");      // twice
                bad.Add(With(good, names[i], v + "!"));
                bad.Add(With(good, names[i], "." + v.Substring(1)));
            }
            bad.Add(With(good, "id", "123456789abcdef"));
            bad.Add(With(good, "id", "0x3456789abcdef0"));
            bad.Add(With(good, "session", "123456789"));
            bad.Add(With(good, "hostkey", key.Substring(2)));
            bad.Add(With(good, "hostkey", key + "00"));
            bad.Add(With(good, "hostkey", new string('0', 64)));
            bad.Add(With(good, "invite", new string('0', 64)));        // that would be the key of an open game
            bad.Add(With(good, "invite", new string('z', 64)));
            bad.Add(With(good, "from", "123456789012345678901"));
            bad.Add(With(good, "from", "a/b"));
            string[] addresses = { "10.0.0.1", "10.0.0.1:", "10.0.0.1:0", "10.0.0.1:65536", "10.0.0.1:99999999999", "10.0.0:3174", "10.0.0.1.1:3174", "10.0.0.256:3174",
                "10.0.0.-1:3174", "10.0.0.01:3174", "10.0.0.1:03174", "10.0.0.1:3174 ", " 10.0.0.1:3174", "10..0.1:3174", "host:3174", "0.0.0.0:3174", "255.255.255.255:3174",
                "224.0.0.1:3174", "240.0.0.1:3174", "10.0.0.1:3174:1", "4294967297.0.0.1:3174", "10.0.0.1:+174" };
            for (int i = 0; i < addresses.Length; i++) bad.Add(With(good, "address", addresses[i]));
            for (int i = 0; i < bad.Count; i++)
            {
                int lines = Native.Kept.Count, sent = World.PacketsSent;
                c.Ticket = bad[i];
                World.Run(300);
                if (c.Invited != 0 || c.State != Node.Idle) { Check(false, "accepted: " + Shown(bad[i])); return; }
                Check(c.Ticket == null && World.PacketsSent == sent, "deleted, and no packet: " + Shown(bad[i]));
                Check(Native.Kept.Count == lines + 1, "one line in the log: " + Shown(bad[i]));
            }
            for (int i = 0; i < Native.Kept.Count; i++)
                Check(!Has(Native.Kept[i], key) && !Has(Native.Kept[i], Value(host, "invite")), "the log has no keys");

            // what a ticket may be: unknown lines, another order, capitals, no newline at the end, the largest size
            string odd = With(good, "address", null) + "address=" + AddressOf(host) + "\nnew thing=a=b\nhostkeys=1\ninvite =x\n";
            odd = With(odd, "hostkey", key.ToUpper()) + "note=";
            odd += new string('x', 2048 - odd.Length);
            c.Ticket = odd;
            Wait(c, Node.Client, 5000, "an unusual but correct ticket joins");
        }

        private static void Fuzz()
        {
            Node host = Hosting(711);
            string good = Relayed(host) + RelayLine(), spoilers = "\n=,.:0g";
            int read = 0;
            for (int n = 0; n < 20000; n++)
            {
                byte[] d = new byte[2049];
                int length = good.Length, changes = World.Random.Next(4);
                for (int i = 0; i < length; i++) d[i] = (byte)good[i];
                for (int i = 0; i < changes; i++)
                    d[World.Random.Next(length)] = World.Random.Next(2) == 0 ? (byte)World.Random.Next(256) : (byte)spoilers[World.Random.Next(spoilers.Length)];
                if (World.Random.Next(3) == 0) length = World.Random.Next(length);
                string problem;
                NetTicket t = NetTicket.Read(d, length, out problem);
                if (t == null) { Check(problem.Length > 0, "a reason"); continue; }
                read++;
                Check(t.From.Length > 0 && t.From.Length <= 20 && t.Port > 0 && t.Port <= 65535 && (t.Relay != null) == (t.Ip == NetTicket.RelayedHost), "a changed ticket is still a whole one: " + t.Ip.ToString("x8"));
            }
            Check(read > 1000 && read < 15000, read.ToString() + " of 20000 could be read");
        }

        private static void Repeated()
        {
            Node host = Hosting(712);
            Node c = Machine("c");
            string t = Ticket(host);
            c.Ticket = t;
            Wait(c, Node.Client, 5000, "joined");
            World.Run(500);
            c.Leave();
            World.Run(1000);
            for (int i = 0; i < 3; i++) { c.Ticket = t; World.Run(3000); }
            Check(c.Invited == 1 && c.State == Node.Idle && host.Players == 1, "the same id counts once");
            Check(Logged("used before"), "which is logged");
            c.Ticket = Ticket(host);
            Wait(c, Node.Client, 5000, "a new id joins again");
        }

        private static void Newer()
        {
            World.Reset(713);
            Node a = Machine("a"), b = Machine("b"), c = Machine("c");
            a.Host();
            b.Host();
            World.Run(100);
            c.Ticket = Ticket(a);
            World.Run(500);
            c.Ticket = Ticket(b);
            World.Run(500);
            Node.Listen();
            World.Run(5000);
            Check(c.Invited == 1, "one invitation");
            Tests.CheckTogether(new Node[] { b, c }, 2);
            // also when the game has the older one already, but has not joined
            Node d = Machine("d");
            d.Ticket = Ticket(a);
            World.Run(1000);
            d.Ticket = Ticket(b);
            World.Run(6000);
            Tests.CheckTogether(new Node[] { b, c, d }, 3);
        }

        // ---- sessions that take nobody

        private static void DeadSession()
        {
            for (int how = 0; how < 4; how++)
            {
                Node host = Hosting(720 + how);
                Node c = Machine("c");
                string t = Ticket(host);
                if (how == 0) host.Leave();
                if (how == 1) host.Crash();
                if (how == 2) host.Host();                                // another session at the same address
                if (how == 3) t = With(t, "address", "10.9.9.9:3174");      // nobody is there
                World.Run(100);
                c.Ticket = t;
                Wait(c, Node.JoiningInvited, 4000, "tries to join");
                long from = World.Now;
                Wait(c, Node.Failed, 10000, "the join fails");
                Check(World.Now - from < 7000 * World.Ms, "within 7 seconds");
                World.Run(15000);
                Check(c.State == Node.Failed && c.Invited == 1 && c.Ticket == null, "and is not tried again");
                if (how == 2) Check(host.Players == 1, "the new session is untouched");
                Node other = Machine("other");
                other.Host();
                World.Run(100);
                c.Ticket = Ticket(other);
                Wait(c, Node.Client, 5000, "the next ticket works");
            }
            // the game asks for an invitation that is not there
            World.Reset(725);
            Node n = Machine("n");
            Native.Node = n;
            NetCellLink.Current = n.CellLink;
            bool thrown = false;
            try { NetworkSession.JoinInvited(1); } catch (NetworkException) { thrown = true; }
            Check(thrown && World.PacketsSent == 0, "without a ticket the join fails at once");
            Native.Node = null;
        }

        private static void FullSession()
        {
            Node host = Hosting(730);
            Node[] four = { host, Machine("b"), Machine("c"), Machine("d") };
            for (int i = 1; i < 4; i++) four[i].Ticket = Ticket(host);
            World.Run(6000);
            Tests.CheckTogether(four, 4);
            Node late = Machine("late");
            late.Ticket = Ticket(host);
            Wait(late, Node.JoiningInvited, 4000, "tries");
            long from = World.Now;
            Wait(late, Node.Failed, 8000, "a full session takes nobody");
            Check(World.Now - from < 1500 * World.Ms, "and says so at once");
            Tests.CheckTogether(four, 4);

            host = Hosting(731);
            string t = Ticket(host);
            host.StartGame();
            late = Machine("late");
            late.Ticket = t;
            Wait(late, Node.Failed, 5000, "a started game takes nobody");
            Check(host.Players == 1 && host.Session.joins == 0, "and does no key exchange for him");
        }

        private static void OtherVersion()
        {
            Node host = Hosting(735);
            Node c = Machine("c");
            int sent = World.PacketsSent;
            c.Ticket = With(Ticket(host), "protocol", "CMN4");
            Wait(c, Node.Failed, 4000, "fails");
            Check(World.PacketsSent == sent && Logged("another version"), "at once, with the reason in the log");
        }

        // ---- who gets in

        private static void PrivateGame()
        {
            Node host = Hosting(740, 3);
            Node finder = Machine("finder"), c = Machine("c");
            bool answered = false;
            World.Filter = delegate (Packet p) { if (p.Data[4] == 2 && p.FromIp == host.Ip) answered = true; return true; };
            finder.QuickMatch();
            World.Run(5000);
            Check(!answered && finder.State == Node.Hosting && finder.Players == 1, "a search does not find it");
            Check(Value(host, "open") == "0", "and the status says so");
            c.Ticket = Ticket(host);
            Wait(c, Node.Client, 5000, "who is invited gets in");
            World.Run(500);
            Tests.CheckTogether(new Node[] { host, c }, 2);
            Node late = Machine("late");
            late.QuickMatch();
            World.Run(5000);
            Check(!answered && late.State == Node.Client && finder.Players == 2 && host.Players == 2, "it stays hidden with the guest inside");
        }

        private static void IntoRoom()
        {
            World.Reset(741);
            Node.Listen();
            Node host = Machine("host"), friend = Machine("friend"), c = Machine("c");
            host.Room = friend.Room = NetCrypto.Random(32);
            host.Host();
            World.Run(100);
            friend.QuickMatch();
            World.Run(4000);
            c.Ticket = Ticket(host);
            World.Run(5000);
            Node[] all = { host, friend, c };
            Tests.CheckTogether(all, 3);
            Tests.StartTraffic(all);
            World.Run(1000);
            Tests.CheckTraffic(all);
        }

        /// <summary>The public key of a private game can be known to an earlier guest. It must not be enough.</summary>
        private static void PrivateSlots()
        {
            for (int slots = 2; slots <= 4; slots++)
            {
                Node host = Hosting(742 + slots, slots);
                for (int i = 0; i < 4; i++)
                {
                    Node x = Machine("x" + i.ToString());
                    Tests.Inject(x, host, Tests.Joining(host, Tests.JoinText(1, 0, x.Name)).Join);      // proves an open game's room key
                    World.Run(50);
                }
                int strangers = Math.Max(0, 4 - slots - 1);      // public slots beside the host's
                Check(host.Players == 1 + strangers, host.Players.ToString() + " players with " + slots.ToString() + " private slots");
                World.Run(10000);      // they are never heard
                Check(host.Players == 1, "only the host is left");
                Node b = Machine("b"), c = Machine("c"), d = Machine("d");
                b.Ticket = Ticket(host);
                c.Ticket = Ticket(host);
                d.Ticket = Ticket(host);
                World.Run(6000);
                Tests.CheckTogether(new Node[] { host, b, c, d }, 4);
            }

            // a second player on the machine of somebody who found the game
            Node h = Hosting(750, 2);
            Node guest = Machine("guest"), friend = Machine("friend");
            guest.QuickMatch();
            Wait(guest, Node.Client, 5000, "one public slot is free");
            AddSecond(guest);
            Check(h.Players == 2, "he cannot bring somebody into a private slot");
            friend.Ticket = Ticket(h);
            Wait(friend, Node.Client, 5000, "an invited player joins");
            AddSecond(friend);
            Check(h.Players == 4, "and can bring somebody, " + h.Players.ToString());
        }
        private static void AddSecond(Node n)
        {
            Native.Node = n;
            n.Session.AddLocalGamer(new SignedInGamer("second", PlayerIndex.Two));
            Native.Node = null;
            World.Run(500);
        }

        private static void Impostor()
        {
            for (int knows = 0; knows < 3; knows++)
            {
                // Somebody took the host's address. He knows the session id and (1) the invite secret, as a former
                // guest does, and (2) also claims to have the host's key. Only its secret half is missing.
                Node host = Hosting(760 + knows);
                string t = Ticket(host);
                NetHosting real = host.Session.hosting;
                host.Crash();
                Node fake = Machine("fake");
                fake.Ip = host.Ip;
                NetHosting h = NetHosting.Create(NetCrypto.NoKey);
                h.Session = real.Session;
                HeardKey = NetCrypto.Copy(h.SessionKey);
                if (knows >= 1) h.Invite = NetCrypto.Copy(real.Invite);
                if (knows == 2) h.SessionKey = real.SessionKey;
                List<SignedInGamer> me = new List<SignedInGamer>();
                me.Add(new SignedInGamer("fake", PlayerIndex.One));
                Native.Node = fake;
                fake.Session = new NetworkSession(h, me, 4, Node.Properties());
                fake.State = Node.Hosting;
                Native.Node = null;
                Node c = Machine("c");
                int forged = 0;
                World.Filter = delegate (Packet p)
                {
                    if (p.Data[4] != 3 || knows != 2) return true;
                    // and he answers with an Accept that is right in everything he can know
                    NetPacket join = new NetPacket();
                    join.Data = Tests.Altered(p.Data, 0, 0);
                    join.Length = p.Data.Length;
                    h.IsProven(join);
                    h.Open(join);      // fails, and leaves what he would have to guess
                    byte[] accept;
                    h.Accept(p.Data, Tests.JoinText(2, 4, 0), NetCrypto.Random(32), out accept);
                    World.Send(fake.Ip, fake.Port, c.Ip, c.Port, accept, accept.Length);
                    forged++;
                    return true;
                };
                c.Ticket = t;
                Wait(c, Node.JoiningInvited, 4000, "tries");
                Wait(c, Node.Failed, 8000, "the impostor is not believed, case " + knows.ToString());
                Check(fake.Players == 1 && (knows != 2 || forged > 5), "and nobody is in his session");
                HeardKey = null;
            }
        }

        private static void WrongInvite()
        {
            for (int how = 0; how < 3; how++)
            {
                Node host = Hosting(770 + how, how == 1 ? 3 : 0);
                if (how == 2) { host.Room = NetCrypto.Random(32); host.Joined = 0; host.Host(); World.Run(1100); }
                Node c = Machine("c");
                string invite = Value(host, "invite");
                c.Ticket = With(Ticket(host), "invite", (invite[0] == '1' ? "2" : "1") + invite.Substring(1));
                Wait(c, Node.JoiningInvited, 4000, "tries");
                Wait(c, Node.Failed, 8000, "a wrong secret does not join, case " + how.ToString());
                Check(host.Players == 1 && host.Joined == 1 && host.Session.joins == 0, "no slot was reserved and no key exchange done");
                // the secret of the session before this one
                host.Joined = 0;
                host.Host();
                World.Run(1100);
                Check(Value(host, "invite") != invite, "each session has its own");
                c.Ticket = With(Ticket(host), "invite", invite);
                Wait(c, Node.JoiningInvited, 4000, "tries");
                Wait(c, Node.Failed, 8000, "nor does an old one");
                Check(host.Players == 1 && host.Joined == 1 && host.Session.joins == 0, "nobody joined");
            }
        }

        private static void Replay()
        {
            Node host = Hosting(780, 3);
            Node c = Machine("c"), enemy = Machine("enemy");
            byte[] join = null;
            World.Filter = delegate (Packet p) { if (p.Data[4] == 3) join = p.Data; return true; };
            c.Ticket = Ticket(host);
            Wait(c, Node.Client, 5000, "joined");
            World.Filter = null;
            World.Run(1000);
            c.Leave();
            World.Run(500);
            Check(host.Players == 1, "left");
            int joins = host.Session.joins;
            for (int i = 0; i < 20; i++) { Tests.Inject(enemy, host, join); Tests.Inject(c, host, join); World.Run(50); }
            Check(host.Players == 1 && host.Session.joins == joins, "a copy of his Join does not bring him back");

            // nor after a flood of strangers' Joins, which the host refuses and remembers, too
            for (int i = 0; i < 4200; i++)
            {
                Tests.Inject(enemy, host, Tests.Joining(host, Tests.JoinText(1, 0, "x")).Join);
                if (i % 40 == 0) World.Step();
            }
            World.Run(200);
            for (int i = 0; i < 20; i++) { Tests.Inject(enemy, host, join); World.Run(50); }
            Check(host.Players == 1, "nor after a flood");

            // the answers are lost until he gives up; the host must learn it, also from the proof with the invite secret
            World.Filter = delegate (Packet p) { return p.ToIp != c.Ip; };
            c.Ticket = Ticket(host);
            Wait(c, Node.JoiningInvited, 4000, "tries");
            World.Run(1000);
            Check(host.Players == 2, "his place is reserved");
            Wait(c, Node.Failed, 8000, "gives up");
            World.Run(100);
            Check(host.Players == 1, "and the place is free at once");
        }

        private static bool Zero(byte[] b)
        {
            for (int i = 0; i < b.Length; i++) if (b[i] != 0) return false;
            return true;
        }
        private static void Wiped()
        {
            Node host = Hosting(785);
            byte[] invite = host.Session.hosting.Invite;
            Check(!Zero(invite), "there is a secret");
            string secret = Value(host, "invite");
            Node c = Machine("c");
            c.Ticket = Ticket(host);
            Wait(c, Node.Client, 5000, "joined");
            World.Run(1500);
            Check(!Has(c.Status, secret) && Value(c, "hostkey") == "", "a guest's status has no secrets");
            // a player who says no
            Node d = Machine("d");
            d.Host();
            d.SaysNo = true;
            d.Ticket = Ticket(host);
            World.Run(5000);
            Check(d.Asked, "asked");
            World.Run(601000);
            Native.Node = d;
            Check(d.CellLink.TakeInvited(null) == null, "a declined invitation is forgotten after a while");
            Native.Node = null;
            host.Leave();
            World.Run(1500);
            Check(Zero(invite), "the secret is wiped with the session");
            Check(!Has(host.Status, secret) && Value(host, "state") == "menu", "and gone from the status file");
            host.Host();
            World.Run(1500);
            secret = Value(host, "invite");
            invite = host.Session.hosting.Invite;
            host.Quit();
            Check(Zero(invite) && !Has(host.Status, secret) && Value(host, "state") == "closed" && Value(host, "invite") == "", "also when the program ends");
        }

        private static void Relay()
        {
            Node host = Hosting(790);
            Node c = Machine("c");
            string[] bad = { Relayed(host), Ticket(host) + RelayLine(), With(Ticket(host), "address", "240.0.0.2:3174") + RelayLine(),
                With(Ticket(host), "address", "240.0.0.1:3175") + RelayLine(), Relayed(host) + "relay=\n", Relayed(host) + "relay=a\nrelay=a\n" };
            for (int i = 0; i < bad.Length; i++)
            {
                c.Ticket = bad[i];
                World.Run(300);
                Check(c.Invited == 0, "accepted: " + Shown(bad[i]));
            }
            World.Filter = delegate (Packet p) { Check(p.ToIp >> 28 != 15, "a packet to the address that stands for the host"); return true; };
            c.Ticket = Relayed(host) + RelayLine();
            Wait(c, Node.Failed, 10000, "a relay that does not answer is a failed join");
            Check(c.Invited == 1, "after one invitation");
            c.Ticket = Relayed(host) + "relay=999.0.113.7:4000," + Hex(16) + "," + Hex(32) + "\n";
            World.Run(5000);
            Check(c.State == Node.Failed && Logged("c: celllink: the relay to host cannot be used"), "nor one that is not an address");

            // the host gets a ticket of its own session
            Node guest = Machine("guest");
            guest.Ticket = Ticket(host);
            Wait(guest, Node.Client, 5000, "joined");
            World.Run(500);
            Node[] both = { host, guest };
            Tests.StartTraffic(both);
            host.Ticket = Relayed(host) + RelayLine();
            World.Run(300);
            Check(Logged("host: net: relay: connecting"), "the relay is used at once");
            Native.Kept.Clear();
            host.Ticket = Ticket(host);
            World.Run(300);
            Check(Logged("host: celllink: ignored a ticket into the session"), "without a relay it is ignored");
            guest.Ticket = Relayed(host) + RelayLine();
            World.Run(5000);
            Check(host.Invited == 0 && guest.Invited == 1 && !Logged("guest: celllink: the relay"), "nobody is invited into his own session");
            Tests.CheckTraffic(both);
            Tests.CheckTogether(both, 2);

            // it arrives late: the session is over, and the host is in the menu or has another one
            string late = Relayed(host) + RelayLine();
            host.Leave();
            guest.Leave();
            host.Ticket = late;
            World.Run(1000);
            host.Host();
            World.Run(1100);
            host.Ticket = With(late, "id", NewId());
            World.Run(5000);
            Check(host.Invited == 0 && host.State == Node.Hosting, "nor into one that he hosted before");

            // it arrives while an invitation waits for the player's answer
            Node far = Machine("far");
            far.Host();
            World.Run(100);
            host.Ticket = Ticket(far);
            World.Run(1000);
            host.Ticket = Relayed(host) + RelayLine();
            World.Run(6000);
            Tests.CheckTogether(new Node[] { far, host }, 2);
        }

        /// <summary>The whole way: two ticket files, a private game, and a relay between two houses.</summary>
        private static void ThroughRelay()
        {
            Node host = Hosting(795, 3);
            SimRelay relay = new SimRelay();
            World.Filter = delegate (Packet p)
            {
                Check(p.FromIp == SimRelay.Ip || p.ToIp == SimRelay.Ip, "a packet that does not go through the relay");
                return true;
            };
            Node guest = Machine("guest"), spy = Machine("spy");
            host.Ticket = Relayed(host) + "relay=" + relay.Add() + "\n";
            World.Run(3000);
            guest.Ticket = Relayed(host) + "relay=" + relay.Add() + "\n";
            Wait(guest, Node.Client, 9000, "joined through the relay");
            World.Run(1500);
            Node[] both = { host, guest };
            Tests.CheckTogether(both, 2);
            Tests.StartTraffic(both);
            World.Run(5000);
            Tests.CheckTraffic(both);
            Check(Values(host.Status, "player").Contains("guest,240.0.0.2"), "the status has no real address: " + host.Status);

            // an open game's public key is known to others, and the relay's operator can make himself a member
            host.Session.PrivateGamerSlots = 0;
            spy.JoinTicket(host.Session.hosting, relay.Add(), false);
            Check(World.RunUntil(delegate { return relay.Bound == 3; }, 3000), "he is in the room");
            World.Run(12000);
            Check(spy.State == Node.Failed && host.Players == 2, "without the invite nobody joins through a relay: " + spy.State.ToString());
            Tests.CheckTogether(both, 2);
        }

        // ---- the status file

        private static List<string> Players(Node n)
        {
            List<string> l = Values(n.Status, "player");
            l.Sort(string.CompareOrdinal);
            return l;
        }

        private static void StatusContents()
        {
            GamerPresence presence = Gamer.SignedInGamers[0].Presence;
            World.Reset(800);
            Node.Listen();
            Node host = Machine("host"), c = Machine("c");
            World.Run(1200);
            Check(host.Status.StartsWith("CELLLINK-STATUS 1\nprotocol=CMN3\nrun=") && host.Status.EndsWith("\nstate=menu\n"), "in the menu: " + host.Status);
            Check(Value(host, "run").Length == 16 && Value(host, "run") != Value(c, "run") && Value(host, "session") == "", "its own run, no session");
            GamerPresenceExtensions.SetPresenceModeString(presence, "Questing");
            World.Run(1200);
            Check(Value(host, "state") == "playing" && Value(host, "session") == "", "alone in a game");
            GamerPresenceExtensions.SetPresenceModeString(presence, "Lobby");
            World.Run(1200);
            Check(Value(host, "state") == "menu", "alone in the character selection");

            host.Host();
            World.Run(1200);
            NetHosting h = host.Session.hosting;
            Check(Value(host, "state") == "lobby" && Value(host, "role") == "host" && Value(host, "players") == "1" && Value(host, "max") == "4", "hosting: " + host.Status);
            Check(Value(host, "session") == h.Session.ToString("x8") && Value(host, "port") == "3174" && Value(host, "open") == "1", "what a friend needs");
            Check(Value(host, "hostkey") == Plain(h.SessionKey) && Value(host, "invite") == Plain(h.Invite), "the keys");
            Check(Value(host, "player") == "host,-", "himself without an address: " + Value(host, "player"));

            // the number that CellLink reads from the answer to a search, which is little-endian
            string found = "";
            World.Filter = delegate (Packet p) { if (p.Data[4] == 2) found = p.Data[13].ToString("x2") + p.Data[12].ToString("x2") + p.Data[11].ToString("x2") + p.Data[10].ToString("x2"); return true; };
            Node e = Machine("e");
            e.QuickMatch();
            World.Run(300);
            World.Filter = null;
            e.Leave();
            Check(found.Length == 8 && Value(host, "session") == found, "the session is the number in Found: " + found);

            c.Ticket = Ticket(host);
            Node d = Machine("d");
            d.Ticket = Ticket(host);
            World.Run(6000);
            List<string> players = Players(host);
            Check(players.Count == 3 && players[0] == "c,10.0.0.2" && players[1] == "d,10.0.0.4" && players[2] == "host,-", "the host knows the addresses: " + host.Status);
            players = Players(c);
            Check(players.Count == 3 && players[0] == "c,-" && players[1] == "d,-" && players[2] == "host,10.0.0.1", "a guest only the host's: " + c.Status);
            Check(Value(c, "role") == "client" && Value(c, "session") == Value(host, "session") && Value(c, "port") + Value(c, "hostkey") + Value(c, "invite") + Value(c, "open") == "", "no secrets there");
            host.StartGame();
            World.Run(1500);
            Check(Value(host, "state") == "playing" && Value(c, "state") == "playing" && Value(host, "open") == "0", "a started game takes nobody");
            c.Leave();
            d.Leave();
            World.Run(1500);
            Check(Value(c, "state") == "menu" && Value(c, "session") == "" && Value(host, "players") == "1", "after leaving");

            host.Host();
            host.Session.PrivateGamerSlots = 3;
            World.Run(1500);
            Check(Value(host, "open") == "0" && Value(host, "invite").Length == 64, "a private game");
            host.Quit();
            Check(host.Status.EndsWith("\nstate=closed\n") && Value(host, "session") == "", "closed");

            // the longest file: XNA's largest session
            World.Reset(801);
            host = Machine("host");
            Native.Node = host;
            List<SignedInGamer> many = new List<SignedInGamer>();
            for (int i = 0; i < 31; i++) many.Add(new SignedInGamer("A player of 20 chars", PlayerIndex.One));
            NetworkSession.current = new NetworkSession(NetHosting.Create(NetCrypto.NoKey), many, 31, Node.Properties());
            host.CellLink.Update();
            Native.Node = null;
            Check(Players(host).Count == 31 && host.Status.Length <= 2048 && host.Status.EndsWith("\n") && Value(host, "open") == "0", "at most 2048 bytes, " + host.Status.Length.ToString());
        }

        private static void StatusBeat()
        {
            World.Reset(810);
            Node.Listen();
            Node host = Machine("host");
            World.Run(50);
            Check(host.StatusWritten.Count == 1 && Value(host, "beat") == "1" && Value(host, "up") == "0", "at the start");
            World.Run(60000);
            int n = host.StatusWritten.Count;
            Check(n >= 6 && n <= 8, "every 10 s when nothing happens, " + n.ToString() + " times in a minute");
            Check(Value(host, "beat") == n.ToString(), "a beat for each");
            int up = int.Parse(Value(host, "up"));
            Check(up >= 50 && up <= 60, "up " + up.ToString());
            string run = Value(host, "run");
            host.Host();
            for (int i = 0; i < 100; i++)
            {
                if (i % 2 == 0) host.StartGame(); else { Native.Node = host; host.Session.EndGame(); Native.Node = null; }
                World.Run(100);
            }
            for (int i = 1; i < host.StatusWritten.Count; i++)
            {
                long gap = (host.StatusWritten[i] - host.StatusWritten[i - 1]) / World.Ms;
                Check(gap >= 1000 && gap <= 11100, "gap of " + gap.ToString() + " ms");
            }
            Check(Value(host, "run") == run && Value(host, "beat") == host.StatusWritten.Count.ToString(), "the same run");

            // without random numbers there is no run, so no file; the game goes on
            World.Reset(811);
            World.NoRandom = true;
            host = Machine("host");
            World.Run(3000);
            Check(host.Status == "", "no status without random numbers");
        }
    }
}
