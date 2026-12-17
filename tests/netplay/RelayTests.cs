// Play through a relay (xna/Xna/NetRelay.cs): a relay in the simulation, written from the protocol, and
// the same machines as in Tests.cs. Vectors made by the real relay check that both speak alike, and with
// "netplay.exe live" (run_tests.py --relay) the machines play through the real one on 127.0.0.1.
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework.Net;

namespace Microsoft.Xna.Framework
{
    /// <summary>The relay's rules without its limits.</summary>
    internal sealed class SimRelay
    {
        internal const uint Ip = 0xC6336401;      // 198.51.100.1
        internal const int Port = 7190;
        private sealed class Member
        {
            internal byte[] Key, Sending, Receiving;
            internal uint Ip;
            internal int Port;
            internal long Number, BoundAt;
            internal readonly Dictionary<long, bool> Seen = new Dictionary<long, bool>();
        }
        private readonly List<Member> members = new List<Member>();
        private readonly byte[] room = new byte[16];
        private long stamp = 1;
        private int boot = 1;
        internal int Passed, Bound;
        internal bool Silent;

        internal SimRelay()
        {
            for (int i = 0; i < 16; i++) room[i] = (byte)World.SystemRandom.Next(256);
            World.Relay = this;
        }
        /// <summary>The ticket's value for one more member; the first is the host.</summary>
        internal string Add()
        {
            Member m = new Member();
            m.Key = new byte[32];
            for (int i = 0; i < 32; i++) m.Key[i] = (byte)World.SystemRandom.Next(256);
            members.Add(m);
            return "198.51.100.1:7190," + RelayTests.Hex(room) + "," + RelayTests.Hex(m.Key);
        }
        internal void Restart()
        {
            boot++;
            for (int i = 0; i < members.Count; i++) { members[i].Sending = null; members[i].BoundAt = 0; }
        }

        private static byte[] Slice(byte[] b, int at, int count) { byte[] s = new byte[count]; Array.Copy(b, at, s, 0, count); return s; }
        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
        private static byte[] Tag(byte[] key, byte[] body)
        {
            byte[] t = new byte[16];
            NativeCrypto.Hash(t, 16, key, body, body.Length);
            return t;
        }
        private static void SendTo(uint ip, int port, byte[] body, byte[] tag)
        {
            byte[] d = new byte[body.Length + 16];
            Array.Copy(body, d, body.Length);
            Array.Copy(tag, 0, d, body.Length, 16);
            World.Send(Ip, Port, ip, port, d, d.Length);
        }
        private static byte[] Header(int type, int size)
        {
            byte[] d = new byte[size];
            d[0] = (byte)'C'; d[1] = (byte)'M'; d[2] = (byte)'R'; d[3] = (byte)'1'; d[4] = (byte)type;
            return d;
        }
        /// <summary>The time and a value that only this relay can make for this address.</summary>
        private byte[] Proof(long time, int member, byte[] nonce, Packet p)
        {
            byte[] h = new NetHash("test").Add((ulong)time).Add((ulong)boot).Add((ulong)member).Add(nonce).Add(p.FromIp).Add((ulong)p.FromPort).Finish(new byte[32], 16);
            byte[] c = new byte[24];
            for (int i = 0; i < 8; i++) c[i] = (byte)(time >> (8 * i));
            Array.Copy(h, 0, c, 8, 16);
            return c;
        }

        internal void Receive(Packet p)
        {
            byte[] d = p.Data;
            if (Silent || d.Length < 21) return;
            byte[] body = Slice(d, 0, d.Length - 16), tag = Slice(d, d.Length - 16, 16);
            if (d[4] == 5) { Pass(p, body, tag); return; }
            if (!Same(Slice(d, 5, 16), room)) return;
            for (int i = 0; i < members.Count; i++)
            {
                Member m = members[i];
                if (d[4] == 1 && d.Length == 53 && Same(tag, new NetHash("CMR1 hello").Add(body).Finish(m.Key, 16)))
                {
                    byte[] nonce = Slice(d, 21, 16), a = Header(2, 29);
                    Array.Copy(Proof(++stamp, i, nonce, p), 0, a, 5, 24);
                    SendTo(p.FromIp, p.FromPort, a, new NetHash("CMR1 challenge").Add(room).Add(nonce).Add(a).Finish(m.Key, 16));
                }
                if (d[4] == 3 && d.Length == 77 && Same(tag, new NetHash("CMR1 prove").Add(body).Finish(m.Key, 16)))
                {
                    byte[] nonce = Slice(d, 21, 16), challenge = Slice(d, 37, 24);
                    long time = (long)NetHandshake.ReadToken(challenge, 0);
                    if (!Same(challenge, Proof(time, i, nonce, p)) || time < m.BoundAt) continue;
                    if (time > m.BoundAt)
                    {
                        m.BoundAt = time;
                        m.Ip = p.FromIp;
                        m.Port = p.FromPort;
                        byte[] both = new NetHash("CMR1 data").Add(room).Add(nonce).Add(challenge).Finish(m.Key, 64);
                        m.Receiving = Slice(both, 0, 32);
                        m.Sending = Slice(both, 32, 32);
                        m.Number = 0;
                        m.Seen.Clear();
                        Bound++;
                    }
                    byte[] a = Header(4, 6);
                    a[5] = (byte)(i + 1);
                    SendTo(p.FromIp, p.FromPort, a, new NetHash("CMR1 welcome").Add(room).Add(nonce).Add(challenge).Add(a).Finish(m.Key, 16));
                }
            }
        }
        private void Pass(Packet p, byte[] body, byte[] tag)
        {
            for (int i = 0; i < members.Count && body.Length >= 14; i++)
            {
                Member m = members[i];
                if (m.Sending == null || m.Ip != p.FromIp || m.Port != p.FromPort || !Same(tag, Tag(m.Receiving, body))) continue;
                long number = (long)NetHandshake.ReadToken(body, 6);
                if (m.Seen.ContainsKey(number)) return;
                m.Seen.Add(number, true);
                int other = body[5] - 1;
                if (other == -1) { Give(m, 0, new byte[0]); return; }
                if (other >= members.Count || members[other].Sending == null || (i != 0 && other != 0)) return;
                Passed++;
                Give(members[other], i + 1, Slice(body, 14, body.Length - 14));
            }
        }
        private static void Give(Member to, int from, byte[] packet)
        {
            byte[] d = Header(5, 14 + packet.Length);
            d[5] = (byte)from;
            to.Number++;
            for (int i = 0; i < 8; i++) d[6 + i] = (byte)(to.Number >> (8 * i));
            Array.Copy(packet, 0, d, 14, packet.Length);
            SendTo(to.Ip, to.Port, d, Tag(to.Sending, d));
        }
    }

    internal static class RelayTests
    {
        internal static void AddTo(Action<string, Action> add)
        {
            add("relay_vectors", Vectors);
            add("relay_ticket_value", TicketValue);
            add("relay_join_2_to_4", Join2To4);
            add("relay_bad_network_4_players", BadNetwork);
            add("relay_bad_network_joining", BadNetworkJoining);
            add("relay_restarts", Restarts);
            add("relay_players_change_address", AddressChange);
            add("relay_loading_for_25s", Loading);
            add("relay_is_away", Away);
            add("relay_beside_lan_players", BesideLan);
            add("relay_member_address_from_the_network", MemberAddress);
            add("relay_forged_packets", Forged);
            add("relay_guest_blocks_joining", JoinFlood);
            add("relay_use_and_stop", UseAndStop);
            add("relay_packet_size_and_rate", Sizes);
        }
        private static void Check(bool ok, string what) { Tests.Check(ok, what); }
        private static string T(long n) { return n.ToString(); }
        internal static string Hex(byte[] b) { return Hex(b, b.Length); }
        private const string Digits = "0123456789abcdef";
        private static string Hex(byte[] b, int length)
        {
            char[] s = new char[2 * length];
            for (int i = 0; i < length; i++) { s[2 * i] = Digits[b[i] >> 4]; s[2 * i + 1] = Digits[b[i] & 15]; }
            return new string(s);
        }
        private static byte[] Bytes(string hex)
        {
            byte[] b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = (byte)(Digits.IndexOf(hex[2 * i]) * 16 + Digits.IndexOf(hex[2 * i + 1]));
            return b;
        }

        /// <summary>Everyone in a house of his own: nobody reaches another one directly.</summary>
        private static Node[] Lobby(int players, int seed, out SimRelay relay)
        {
            World.Reset(seed);
            relay = new SimRelay();
            Node[] n = new Node[players];
            for (int i = 0; i < players; i++) n[i] = new Node("p" + T(i));
            World.Filter = delegate (Packet p)
            {
                if (p.FromIp != SimRelay.Ip && p.ToIp != SimRelay.Ip) Check(false, "a packet that does not go through the relay");
                return true;
            };
            n[0].Host();
            n[0].EnterRelay(relay.Add());
            for (int i = 1; i < players; i++) Join(n[i], n[0], relay);
            World.Run(500);
            Tests.CheckTogether(n, players);
            return n;
        }
        private static void Join(Node who, Node host, SimRelay relay)
        {
            who.JoinTicket(host.Session.hosting, relay.Add());
            Check(World.RunUntil(delegate { return who.State != Node.Joining; }, 8000) && who.State == Node.Client, who.Name + " joins");
        }
        private static void CheckTraffic(Node[] n)
        {
            for (int i = 0; i < n.Length; i++) n[i].Traffic = false;
            long from = World.Now;
            Check(World.RunUntil(delegate { return Tests.CaughtUp(n); }, 60000), "not every reliable message arrived");
            if (World.Now - from > 10000 * World.Ms) Tests.Note("the last message took " + T((World.Now - from) / World.Ms) + " ms");
            for (int i = 0; i < n.Length; i++) Check(n[i].Error.Length == 0 && n[i].Left == 0, n[i].Name + ": " + n[i].Error + " left " + T(n[i].Left));
            Tests.CheckTogether(n, n.Length);
        }

        /// <summary>celllink, server/test_relay.py, has the same bytes: they came out of the real relay.</summary>
        private static void Vectors()
        {
            const string Hello = "434d523101000102030405060708090a0b0c0d0e0fa0a1a2a3a4a5a6a7a8a9aaabacadaeaf4a645eb9afaf283ba01a05ed045827e6";
            const string Challenge = "434d52310200ca9a3b0000000053fb306ba54fd91409baad960c7c402337d117779046f42ee3b0f051d934ca1f";
            const string Prove = "434d523103000102030405060708090a0b0c0d0e0fa0a1a2a3a4a5a6a7a8a9aaabacadaeaf00ca9a3b0000000053fb306ba54fd91409baad960c7c4023ab997e5a90b4b24b547d1230102e1ccc";
            const string Welcome = "434d523104022409cc4752cab3ff34dafeb8627bd344";
            const string ToHost = "434d523105010100000000000000434d4e3320746f2074686520686f737401bbf3879c60eed58248fe13de1f26df";
            const string FromHost = "434d523105010100000000000000434d4e332066726f6d2074686520686f737443d115809902521d43b006a1b4dfa868";
            World.Reset(1);
            Node a = new Node("a");
            List<string> sent = new List<string>();
            World.Filter = delegate (Packet p) { sent.Add(Hex(p.Data)); return false; };
            World.FixedRandom = Bytes("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf");
            Native.Node = a;
            Check(NetRelay.Use("198.51.100.1:7190,000102030405060708090a0b0c0d0e0f,202122232425262728292a2b2c2d2e2f303132333435363738393a3b3c3d3e3f", 7), "the value is taken");
            NetRelay.Update();
            Check(sent.Count == 1 && sent[0] == Hello, "Hello");
            Check(Receive(Challenge) == 0 && sent.Count == 2 && sent[1] == Prove, "Prove");
            Check(Receive(Welcome) == 0 && NetRelay.link.Connected, "Welcome");
            byte[] text = new byte[16];
            for (int i = 0; i < 16; i++) text[i] = (byte)"CMN3 to the host"[i];
            NetTransport.SendRaw(NetRelay.AddressOf(1), NetRelay.Port, text);
            Check(sent.Count == 3 && sent[2] == ToHost, "Data to the relay");
            Check(Receive(FromHost) == 18 && received == "434d4e332066726f6d2074686520686f7374" && receivedIp == NetRelay.AddressOf(1), "Data from the relay");
            Check(Receive(FromHost) == 0, "only once");
            Native.Node = null;
        }
        private static string received;
        private static uint receivedIp;
        /// <summary>Gives a packet from the relay's address to the layer; returns the size of what is for the session.</summary>
        private static int Receive(string hex)
        {
            byte[] buffer = new byte[2048], d = Bytes(hex);
            Array.Copy(d, buffer, d.Length);
            int length = d.Length, port = SimRelay.Port;
            receivedIp = SimRelay.Ip;
            if (!NetRelay.Receive(buffer, ref length, ref receivedIp, ref port)) return 0;
            received = Hex(buffer, length);
            return length;
        }

        private static void TicketValue()
        {
            const string Room = "000102030405060708090a0b0c0d0e0f", Key = "202122232425262728292a2b2c2d2e2f303132333435363738393A3B3C3D3E3F", Rest = "," + Room + "," + Key;
            World.Reset(1);
            string[] good = { "1.2.3.4:1" + Rest, "192.168.100.200:65535" + Rest };
            string[] bad = { null, "", ",", "1.2.3.4", "1.2.3.4:", "1.2.3:7190" + Rest, "1.2.3.4.5:7190" + Rest, "1.2.3.256:7190" + Rest, "1.2..4:7190" + Rest,
                "-1.2.3.4:7190" + Rest, "1.2.3.4:0" + Rest, "1.2.3.4:65536" + Rest, "1.2.3.4:9999999999" + Rest, "0.2.3.4:1" + Rest, "224.0.0.1:1" + Rest,
                "240.0.0.1:1" + Rest, "255.255.255.255:1" + Rest, "1.2.3.4:1" + Rest + "0", "1.2.3.4:1," + Room + "," + Key.Substring(1), "1.2.3.4:1," + Room + Key + ",",
                "1.2.3.4:1," + Room.Substring(1) + "g," + Key, "1.2.3.4:1," + Room + ";" + Key, "1.2.3.4:1," + Room + "," + Key.Substring(1) + " ", "1.2.3.4:1," + Room, "1.2.3.4:1,", " " + good[0] };
            Native.Node = new Node("a");
            for (int i = 0; i < bad.Length; i++) Check(!NetRelay.Use(bad[i], 1) && NetRelay.link == null, "refused: " + bad[i]);
            for (int i = 0; i < good.Length; i++)
            {
                Check(NetRelay.Use(good[i], 1), "taken: " + good[i]);
                for (int k = 0; k < bad.Length; k++) Check(!NetRelay.Use(bad[k], 2) && NetRelay.link.Session == 1, "a bad one changes nothing");
            }
            Native.Node = null;
        }

        private static void Join2To4()
        {
            for (int players = 2; players <= 4; players++)
            {
                SimRelay relay;
                Node[] n = Lobby(players, 500 + players, out relay);
                Tests.StartTraffic(n);
                World.Run(20000);
                for (int i = 1; i < players; i++) Check(n[0].Session.connections[i - 1].Ip == 0xF0000001u + (uint)i, "the host knows members only");
                CheckTraffic(n);
                n[players - 1].Leave();
                World.Run(500);
                Check(n[0].Players == players - 1 && n[players - 1].Relay == null, "a player leaves, and his relay is closed");
                n[0].Leave();
                World.Run(500);
                for (int i = 1; i < players - 1; i++) Check(n[i].State == Node.Ended && n[i].Relay == null, "the host leaves");
            }
        }

        private static void BadNetwork()
        {
            for (int seed = 1; seed <= 6; seed++)
            {
                SimRelay relay;
                Node[] n = Lobby(4, 520 + seed, out relay);
                World.Loss = 2 * seed;       // on each of the two to four ways of a message
                World.Duplicate = 20;
                World.MaxDelayMs = 20 * seed;
                Tests.StartTraffic(n);
                World.Run(60000);
                CheckTraffic(n);
            }
        }

        private static void BadNetworkJoining()
        {
            int failed = 0;
            for (int seed = 1; seed <= 40; seed++)
            {
                World.Reset(540 + seed);
                SimRelay relay = new SimRelay();
                World.Loss = 10;
                World.Duplicate = 20;
                World.MaxDelayMs = 60;
                Node[] n = new Node[4];
                for (int i = 0; i < 4; i++) n[i] = new Node("p" + T(i));
                n[0].Host();
                n[0].EnterRelay(relay.Add());
                for (int i = 1; i < 4; i++) n[i].JoinTicket(n[0].Session.hosting, relay.Add());      // all at once
                World.Run(8000);
                for (int i = 1; i < 4; i++) if (n[i].State != Node.Client) failed++;
            }
            Check(failed == 0, T(failed) + " of 120 could not join");
        }

        private static void Restarts()
        {
            SimRelay relay;
            Node[] n = Lobby(4, 530, out relay);
            World.Loss = 5;
            World.MaxDelayMs = 60;
            Tests.StartTraffic(n);
            for (int round = 0; round < 3; round++)
            {
                World.Run(10000);
                relay.Restart();
                int bound = relay.Bound;
                long from = World.Now;
                Check(World.RunUntil(delegate { return relay.Bound >= bound + 4; }, 10000), "everyone is back");
                Tests.Note("back after " + T((World.Now - from) / World.Ms) + " ms");
            }
            World.Run(5000);
            CheckTraffic(n);
        }

        private static void AddressChange()
        {
            SimRelay relay;
            Node[] n = Lobby(4, 531, out relay);
            World.Loss = 5;
            World.MaxDelayMs = 60;
            Tests.StartTraffic(n);
            for (int round = 0; round < 8; round++)
            {
                World.Run(8000);
                Node moves = n[round % 4];      // also the host
                if (round < 4) moves.Port += 100; else moves.Ip += 0x01000000;
                int bound = relay.Bound;
                Check(World.RunUntil(delegate { return relay.Bound > bound; }, 10000), moves.Name + " is back");
            }
            World.Run(5000);
            CheckTraffic(n);
        }

        private static void Loading()
        {
            SimRelay relay;
            Node[] n = Lobby(3, 532, out relay);
            Tests.StartTraffic(n);
            World.Run(2000);
            int bound = relay.Bound;
            n[0].Stall(25000);
            World.Run(30000);
            n[1].Stall(25000);
            World.Run(30000);
            Check(relay.Bound == bound, "who was loading does not think that the relay is gone");
            CheckTraffic(n);
        }

        private static void Away()
        {
            SimRelay relay;
            Node[] n = Lobby(3, 533, out relay);
            Tests.StartTraffic(n);
            World.Run(2000);
            relay.Silent = true;
            World.Run(20000);
            relay.Silent = false;
            World.Run(5000);
            CheckTraffic(n);      // 20 s without the relay
            relay.Silent = true;
            World.Run(40000);
            Check(n[0].InSession && n[0].Players == 1 && n[1].State == Node.Ended && n[2].State == Node.Ended, "40 s end the connections, as without a relay");
            int before = World.PacketsSent;
            World.Run(60000);
            Check(World.PacketsSent - before < 40, "the host who waits sends little: " + T(World.PacketsSent - before));
        }

        private static void BesideLan()
        {
            World.Reset(534);
            SimRelay relay = new SimRelay();
            Node host = new Node("host"), lan = new Node("lan"), far = new Node("far");
            Node[] all = { host, lan, far };
            host.Host();
            lan.QuickMatch();
            Check(World.RunUntil(delegate { return lan.State == Node.Client; }, 8000), "the player in the same network joins");
            host.Traffic = lan.Traffic = true;
            World.Run(5000);

            int direct = 0, longest = 0;
            long last = World.Now;
            World.Filter = delegate (Packet p)
            {
                bool own = p.FromIp == lan.Ip || p.ToIp == lan.Ip;
                Check(!own || (p.FromIp != SimRelay.Ip && p.ToIp != SimRelay.Ip), "he has nothing to do with the relay");
                if (p.FromIp == host.Ip && p.ToIp == lan.Ip)
                {
                    direct++;
                    longest = (int)Math.Max(longest, (World.Now - last) / World.Ms);
                    last = World.Now;
                }
                return true;
            };
            string value = relay.Add();
            host.EnterRelay(value);
            World.Run(5000);
            far.Late = true;
            Join(far, host, relay);
            host.EnterRelay(value);      // CellLink writes the ticket again for the next friend
            far.Traffic = true;
            World.Run(10000);
            Check(relay.Bound == 2, "the same value does not connect again");
            CheckTraffic(all);

            // the relay goes away: only the player behind it is lost
            last = World.Now;
            host.Traffic = lan.Traffic = true;
            relay.Silent = true;
            World.Run(40000);
            Check(far.State == Node.Ended && host.Players == 2 && lan.Players == 2 && lan.InSession, "the others play on");
            Check(direct > 500 && longest < 100, "no pause for the player in the same network: " + T(longest) + " ms");
            host.Traffic = lan.Traffic = false;
            Check(World.RunUntil(delegate { return host.HeardFrom(lan).Reliable == lan.SentReliable && lan.HeardFrom(host).Reliable == host.SentReliable; }, 10000), "and lost nothing");
            Check(host.Error.Length == 0 && lan.Error.Length == 0, host.Error + lan.Error);
        }

        /// <summary>Somebody in the same network writes a member's address on his packets.</summary>
        private static void MemberAddress()
        {
            SimRelay relay;
            Node[] n = Lobby(2, 535, out relay);
            Node host = n[0], far = n[1], searcher = new Node("searcher");
            uint member = NetRelay.AddressOf(2);
            byte[] find = null;
            World.Filter = delegate (Packet p) { if (p.FromIp == searcher.Ip && p.Data[4] == 1) find = p.Data; return true; };
            searcher.QuickMatch();
            World.Run(100);
            searcher.Leave();
            Check(find != null, "a search");

            int toMember = 0, answers = 0;
            World.Filter = delegate (Packet p)
            {
                if (NetRelay.IsMember(p.ToIp)) toMember++;
                if (p.FromIp == host.Ip && p.ToIp != SimRelay.Ip) answers++;
                return true;
            };
            for (uint ip = 0xF0000000; ip < 0xF0000008; ip++) World.Send(ip, NetRelay.Port, host.Ip, host.Port, find, find.Length);
            World.Send(0xFFFFFFFE, 3174, host.Ip, host.Port, find, find.Length);
            World.Run(50);
            Check(answers == 0 && toMember == 0, "no answer to a member who comes past the relay");

            // even a genuine packet of his: what comes directly is not his
            Native.Node = far;
            NetConnection mine = far.Session.connections[0];
            byte[] leave = mine.Seal(mine.Begin(NetPacketType.Leave));
            Native.Node = null;
            World.Send(member, NetRelay.Port, host.Ip, host.Port, leave, leave.Length);
            World.Run(100);
            Check(host.Players == 2 && host.Session.connections[0].Ip == member, "a genuine Leave past the relay counts for nothing");
            World.Send(searcher.Ip, searcher.Port, host.Ip, host.Port, find, find.Length);
            World.Run(50);
            Check(answers == 1, "the same search from a real address is answered");
            answers = 0;
            int passed = relay.Passed, frames = 0;
            World.Filter = delegate (Packet p) { if (p.FromIp == host.Ip && p.ToIp == SimRelay.Ip && p.Data.Length == 30 + 9 + 1 + 4 + 32 + 9) frames++; return true; };
            Native.Node = far;
            NetTransport.SendRaw(NetRelay.AddressOf(1), NetRelay.Port, find);
            Native.Node = null;
            World.Run(100);
            Check(relay.Passed > passed && frames == 0, "a search through the relay is not answered: the answer is enough to join");
            Native.Node = far;
            NetTransport.SendRaw(NetRelay.AddressOf(1), NetRelay.Port, leave);
            Native.Node = null;
            World.Run(100);
            Check(host.Players == 1, "and the same Leave through the relay counts");
        }

        private static void Forged()
        {
            SimRelay relay;
            Node[] n = Lobby(2, 536, out relay);
            Node host = n[0];
            List<byte[]> seen = new List<byte[]>();
            World.Filter = delegate (Packet p) { if (p.FromIp == SimRelay.Ip && p.ToIp == host.Ip) seen.Add(p.Data); return true; };
            Tests.StartTraffic(n);
            World.Run(1000);
            n[0].Traffic = n[1].Traffic = false;
            World.Run(500);
            World.Filter = null;
            Native.Node = host;
            NetRelayLink link = NetRelay.link;
            Random r = new Random(5);
            Check(seen.Count > 50, "packets to alter");
            for (int i = 0; i < seen.Count; i++) Check(Receive(Hex(seen[i])) == 0, "a packet that was here before");
            int lines = Native.LogLines;
            for (int i = 0; i < 5000; i++)
            {
                byte[] whole = seen[r.Next(seen.Count)], d = new byte[whole.Length];
                Array.Copy(whole, d, d.Length);
                // a new number, or else it would be refused as a copy
                if (i % 2 == 0) d[6 + r.Next(8)] ^= (byte)(1 + r.Next(255));
                else d[4] = (byte)r.Next(6);
                if (i % 3 == 0) d[r.Next(d.Length)] ^= (byte)(1 + r.Next(255));
                if (i % 5 == 0) { byte[] cut = new byte[r.Next(d.Length)]; Array.Copy(d, cut, cut.Length); d = cut; }
                if (Receive(Hex(d)) != 0) { Check(false, "a forged packet is taken"); break; }
            }
            Check(NetRelay.link == link && link.Connected && Native.LogLines == lines, "nothing has changed");
            Native.Node = null;
            n[0].Traffic = n[1].Traffic = true;
            World.Run(5000);
            CheckTraffic(n);
        }

        /// <summary>A member sends Joins that pass the cheap checks and fail the expensive one, as many as he can.</summary>
        private static void JoinFlood()
        {
            for (int seed = 1; seed <= 6; seed++)
            {
                SimRelay relay;
                Node[] n = Lobby(2, 560 + seed, out relay);
                Node host = n[0], evil = n[1], friend = new Node("friend"), lan = new Node("lan");
                byte[] join = null;
                World.Filter = null;
                string value = relay.Add();
                Native.Node = evil;
                NetHosting h = host.Session.hosting;
                NetJoining j = NetJoining.Create(h.Session, h.SessionKey, NetCrypto.NoKey);
                j.Write(new byte[20]);
                join = j.Join;
                join[NetHandshake.JoinTextAt] ^= 1;
                Array.Copy(new NetHash("CMN3 proof").Add(h.SessionKey).Add(join, 0, NetHandshake.JoinProofAt).Finish(NetCrypto.NoKey, 16), 0, join, NetHandshake.JoinProofAt, 16);
                Native.Node = null;
                int most = 0;
                evil.Game = delegate (Node who)
                {
                    for (int i = 0; i < 8; i++) NetTransport.SendRaw(NetRelay.AddressOf(1), NetRelay.Port, join);
                    most = Math.Max(most, host.Session.joins);
                };
                World.Run(2500);      // for 2 s the host waits for an answer of the program that is at his address
                host.Session.joins = most = 0;
                World.Run(500);
                Check(most > 0 && most <= 2, "he gets 2 key exchanges a second: " + T(most));
                friend.JoinTicket(h, value);
                lan.QuickMatch();
                World.RunUntil(delegate { return friend.State == Node.Client && lan.State == Node.Client; }, 8000);
                Check(friend.State == Node.Client && lan.State == Node.Client, "others still join");
            }
        }

        private static void UseAndStop()
        {
            World.Reset(537);
            SimRelay relay = new SimRelay();
            Node host = new Node("host"), b = new Node("b");
            host.Host();
            string own = relay.Add(), friend = relay.Add();
            // the host has not entered the room: the join fails in its usual time, and the relay is closed
            b.JoinTicket(host.Session.hosting, friend);
            long from = World.Now;
            Check(World.RunUntil(delegate { return b.State == Node.Failed; }, 10000) && (World.Now - from) / World.Ms < 6500, "fails like any join");
            Check(b.Relay == null, "and leaves the relay");
            b.JoinTicket(host.Session.hosting, friend);
            World.Run(2000);
            host.EnterRelay(own);
            Check(World.RunUntil(delegate { return b.State == Node.Client; }, 4000), "the host may come later");
            World.Run(300);

            Native.Node = b;
            NetRelay.Stop(host.Session.hosting.Session + 1);
            Check(NetRelay.link != null, "another session's end changes nothing");
            Native.Node = null;

            // a game that gives up a join without waiting for it, and then hosts
            Node c = new Node("c");
            c.JoinTicket(host.Session.hosting, relay.Add());
            World.Run(50);
            Check(c.Relay != null, "connecting");
            c.Host();
            Check(c.Relay == null, "a new session does not stay in the old room");
            host.Leave();
            Check(host.Relay == null, "the host's session is over");
        }

        private static void Sizes()
        {
            SimRelay relay;
            Node[] n = Lobby(4, 538, out relay);
            int largest = 0;
            World.Filter = delegate (Packet p) { largest = Math.Max(largest, p.Data.Length); return true; };
            n[1].SendReliable(5000);
            World.Run(500);
            Check(largest == 1184, "the largest packet has " + T(largest) + " bytes, not 1184");

            // the game at its usual rate: 20 messages a second to each of the others
            for (int size = 100; size <= 300; size += 100)
            {
                int bytes = 0, packets = 0;
                World.Filter = delegate (Packet p) { if (p.ToIp == SimRelay.Ip) { bytes += p.Data.Length + 28; packets++; } return true; };
                byte[] body = new byte[size];
                for (int i = 0; i < 4; i++)
                {
                    int frame = 0;
                    n[i].Game = delegate (Node who)
                    {
                        PacketReader r = new PacketReader();
                        NetworkGamer from;
                        while (who.Session.LocalGamers[0].IsDataAvailable) who.Session.LocalGamers[0].ReceiveData(r, out from);
                        if (++frame % 3 != 0) return;
                        PacketWriter w = new PacketWriter();
                        w.Write(body);
                        who.Session.LocalGamers[0].SendData(w, SendDataOptions.InOrder);
                    };
                }
                World.Run(10000);
                Tests.Note(T(size) + " bytes a message: the relay gets " + T(packets / 10) + " packets and " + T(bytes / 10000) + " KB a second, and sends as much");
                Check(packets / 10 > 340 && packets / 10 < 420, "about 360 packets a second");
            }
        }

        /// <summary>netplay.exe live VALUE1 VALUE2 ...: a game through the real relay, which run_tests.py stops
        /// and starts again in the middle. Real sockets on 127.0.0.1, real time.</summary>
        internal static void Live(string[] args)
        {
            World.Reset(600);
            World.Live = true;
            Node[] n = new Node[args.Length - 1];
            for (int i = 0; i < n.Length; i++)
            {
                n[i] = new Node("p" + T(i));
                n[i].Port = Native.LiveOpen();
                Check(n[i].Port != 0, "a socket");
            }
            n[0].Host();
            n[0].EnterRelay(args[1]);
            for (int i = 1; i < n.Length; i++) n[i].JoinTicket(n[0].Session.hosting, args[i + 1]);
            Check(World.RunUntil(delegate { for (int i = 1; i < n.Length; i++) if (n[i].State != Node.Client) return false; return true; }, 8000), "everyone joins");
            World.Run(500);
            Tests.CheckTogether(n, n.Length);
            Tests.StartTraffic(n);
            World.Run(20000);
            CheckTraffic(n);
            for (int i = 0; i < n.Length; i++) Tests.Note(n[i].Name + " sent " + T(n[i].SentReliable) + " reliable and " + T(n[i].SentUnreliable) + " other messages");
        }
    }
}
