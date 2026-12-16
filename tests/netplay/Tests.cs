// The netplay tests (see Simulation.cs). "netplay.exe" lists them; "netplay.exe <name>" runs one.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.Xna.Framework.GamerServices;
using Microsoft.Xna.Framework.Net;

namespace Microsoft.Xna.Framework
{
    internal static class Tests
    {
        private static int failures;
        internal static void Check(bool ok, string what)
        {
            if (ok) return;
            failures++;
            Console.WriteLine("  FAIL: " + what);
        }
        internal static void Note(string s) { Console.WriteLine("  " + s); }
        private static string T(int n) { return n.ToString(); }
        private static string T(long n) { return n.ToString(); }

        private static readonly List<string> names = new List<string>();
        private static readonly List<Action> actions = new List<Action>();
        private static void Add(string name, Action a) { names.Add(name); actions.Add(a); }

        public static int Main(string[] args)
        {
            Add("join_2_to_4", Join2To4);
            Add("states_and_joining_a_started_game", States);
            Add("data_before_a_join_is_read_first", DataBeforeJoin);
            Add("loader_thread_waits_for_players", LoaderThread);
            Add("bad_network_4_players", BadNetwork);
            Add("bad_network_joining", BadNetworkJoining);
            Add("stall_one_side_25s", StallOneSide);
            Add("stall_both_sides_25s", StallBothSides);
            Add("stall_longer_than_timeout_everyone", StallEveryone);
            Add("stall_dropped_client_learns", DroppedClientLearns);
            Add("quit_in_lobby_and_level", Quit);
            Add("host_quits", HostQuits);
            Add("host_restarts", HostRestarts);
            Add("crash_times_out", CrashTimesOut);
            Add("crash_and_rejoin_full_lobby", CrashAndRejoin);
            Add("quit_and_rejoin_repeatedly", RejoinRepeatedly);
            Add("late_accept_leaves_no_ghost", LateAccept);
            Add("abandoned_join_leaves_no_ghost", AbandonedJoin);
            Add("old_join_leaves_no_ghost", OldJoin);
            Add("quick_match_together", QuickMatchTogether);
            Add("equal_long_names", EqualNames);
            Add("empty_and_long_messages", EmptyAndLong);
            Add("too_long_message", TooLong);
            Add("hostile_huge_string", HugeString);
            Add("hostile_spoofed_packets", Spoofed);
            Add("hostile_far_ahead_acknowledgement", FarAheadAcknowledgement);
            Add("hostile_broken_join_does_not_kick", BrokenJoin);
            Add("hostile_flood", Flood);
            Add("hostile_fuzz", Fuzz);
            Add("hostile_fuzz_by_a_player", FuzzByPlayer);
            Add("hostile_search_answers", SearchAnswers);
            Add("hostile_game_message", GameMessage);
            Add("hostile_game_message_of_host", GameMessageOfHost);
            Add("hostile_game_state", GameState);
            Add("own_exception_ends_the_game", OwnException);
            Add("hostile_no_acknowledgements", NoAcknowledgements);
            Add("hostile_join_flood", JoinFlood);
            Add("hostile_host", HostileHost);
            Add("tokens_cannot_be_predicted", Tokens);
            Add("hostile_file_names", FileNames);
            RulesTests.AddTo(Add);
            if (args.Length == 0) { for (int i = 0; i < names.Count; i++) Console.WriteLine(names[i]); return 0; }
            Native.Verbose = args.Length > 1;
            for (int i = 0; i < names.Count; i++) if (names[i] == args[0]) { actions[i](); return failures == 0 ? 0 : 1; }
            Console.WriteLine("  FAIL: no such test");
            return 2;
        }

        // ---- helpers

        private static string Roster(Node n)
        {
            List<string> l = new List<string>();
            for (int i = 0; i < n.Session.AllGamers.Count; i++) l.Add(n.Session.AllGamers[i].Id.ToString() + "=" + n.Session.AllGamers[i].Gamertag);
            l.Sort(string.CompareOrdinal);
            string s = "";
            for (int i = 0; i < l.Count; i++) s += l[i] + " ";
            return s;
        }

        /// <summary>A lobby: the first machine hosts, the others find and join it one after the other.</summary>
        internal static Node[] Lobby(int players, int seed)
        {
            World.Reset(seed);
            Node[] n = new Node[players];
            for (int i = 0; i < players; i++) n[i] = new Node("p" + T(i));
            n[0].Host();
            for (int i = 1; i < players; i++)
            {
                n[i].QuickMatch();
                Node joining = n[i];
                Check(World.RunUntil(delegate { return joining.State == Node.Client; }, 8000), joining.Name + " joins");
            }
            World.Run(500);
            CheckTogether(n, players);
            return n;
        }
        internal static void CheckTogether(Node[] n, int players)
        {
            string host = null;
            for (int i = 0; i < n.Length; i++)
            {
                if (!n[i].Alive) continue;
                if (!n[i].InSession) { Check(false, n[i].Name + " is not in a session, state " + T(n[i].State)); continue; }
                string r = Roster(n[i]);
                if (host == null) host = r;
                Check(r == host, "the player lists differ: " + host + "/ " + r);
                Check(n[i].Players == players, n[i].Name + " sees " + T(n[i].Players) + " players, not " + T(players));
            }
        }
        private static void StartTraffic(Node[] n) { for (int i = 0; i < n.Length; i++) n[i].Traffic = true; }
        private static bool CaughtUp(Node[] n)
        {
            for (int a = 0; a < n.Length; a++)
                for (int b = 0; b < n.Length; b++)
                    if (a != b && n[a].Alive && n[b].Alive && n[a].HeardFrom(n[b]).Reliable != n[b].SentReliable) return false;
            return true;
        }
        /// <summary>Everyone stops talking; everything reliable must then arrive.</summary>
        private static void CheckTraffic(Node[] n)
        {
            for (int i = 0; i < n.Length; i++) n[i].Traffic = false;
            Check(World.RunUntil(delegate { return CaughtUp(n); }, 20000), "not every reliable message arrived");
            for (int i = 0; i < n.Length; i++) Check(n[i].Error.Length == 0, n[i].Error);
        }

        private static byte[] lastData;
        /// <summary>Remembers the last Data packet sent by a machine, as an observer in the middle would.</summary>
        private static void Watch(Node from)
        {
            World.Filter = delegate (Packet p) { if (p.Data[4] == 7 && p.FromIp == from.Ip) lastData = p.Data; return true; };
        }
        private static void Inject(Node from, Node to, byte[] data) { World.Send(from.Ip, from.Port, to.Ip, to.Port, data, data.Length); }
        private static byte[] Header(int type, int extra)
        {
            byte[] d = new byte[9 + extra];
            Array.Copy(lastData, d, 9);      // magic and session id
            d[4] = (byte)type;
            return d;
        }
        private static void Put(byte[] d, int at, uint v) { for (int i = 0; i < 4; i++) d[at + i] = (byte)(v >> (8 * i)); }
        /// <summary>Where Data's fields begin: from CMN2 on a token comes first.</summary>
        private static int Body { get { return lastData[3] == (byte)'1' ? 9 : 13; } }

        // ---- joining and playing

        private static void Join2To4()
        {
            for (int players = 2; players <= 4; players++)
            {
                Node[] n = Lobby(players, players);
                n[0].StartGame();
                StartTraffic(n);
                World.Run(10000);
                CheckTraffic(n);
                CheckTogether(n, players);
                for (int i = 0; i < players; i++)
                {
                    Check(n[i].Session.SessionState == NetworkSessionState.Playing, n[i].Name + " is playing");
                    Check(n[i].Joined == players, n[i].Name + " got " + T(n[i].Joined) + " GamerJoined");
                    Check(n[i].Session.RemoteGamers.Count == players - 1 && n[i].Session.LocalGamers.Count == 1, "local and remote players");
                }
            }
        }

        private static void States()
        {
            // XNA 4.0's numbers: compiled games contain them
            Check((int)NetworkSessionState.Lobby == 0 && (int)NetworkSessionState.Playing == 1 && (int)NetworkSessionState.Ended == 2, "the numbers of NetworkSessionState");
            Node[] n = Lobby(2, 8);
            n[0].StartGame();
            World.Run(300);
            Check((int)n[1].Session.SessionState == 1, "the client is playing");
            Node late = new Node("late");
            late.QuickMatch();
            World.Run(6000);
            Check(late.State == Node.Hosting && n[0].Players == 2, "a started game with AllowJoinInProgress off takes nobody in");
        }

        private static void DataBeforeJoin()
        {
            Node[] n = Lobby(2, 9);
            n[0].SendReliable(20);
            World.Run(200);
            Node c = new Node("c");
            c.QuickMatch();
            World.RunUntil(delegate { return c.State == Node.Joining; }, 5000);
            n[1].Stall(1000);
            n[0].SendReliable(20);
            World.Run(1500);
            Check(n[1].Players == 3, "c joined");
            Check(n[1].ReliableWhenLastJoined == 2, "what the host sent before c joined is read before GamerJoined");
        }

        private static bool loaded;
        /// <summary>A loader that waits until every other player has reported, as games write it. Returns
        /// the number of milliseconds it waited, or -1 when it never ended. Deaf: it missed the reports.</summary>
        private static int LoadAndWait(Node me, bool deaf = false)
        {
            long began = World.Now;
            loaded = false;
            Thread t = new Thread(delegate ()
            {
                for (int i = 0; i < 4000; i++)
                {
                    bool waiting = false;
                    foreach (NetworkGamer g in me.Session.RemoteGamers)
                        if (!me.From.ContainsKey(g.Id) || me.From[g.Id].Reliable == 0 || deaf) waiting = true;
                    if (!waiting) { loaded = true; return; }
                }
            });
            t.Start();
            return loaded ? (int)((World.Now - began) / World.Ms) : -1;
        }

        private static void LoaderThread()
        {
            Node[] n = Lobby(3, 11);
            n[0].SendReliable(10);
            long slow = World.Now + 5000 * World.Ms;      // when the third machine has loaded
            NetworkSession.FrameWhileWaiting = delegate
            {
                World.Step();
                if (World.Now >= slow && n[2].SentReliable == 0) n[2].SendReliable(10);
                return true;
            };
            int ms = LoadAndWait(n[1]);
            Check(ms >= 5000 && ms < 6000, "waits for the slow player, " + T(ms) + " ms");
            Check(n[1].Session.RemoteGamers.Count == 2, "the game still sees both");

            bool ending = false;
            NetworkSession.FrameWhileWaiting = delegate { World.Step(); return !ending; };
            n = Lobby(2, 15);
            n[0].Traffic = true;
            World.Run(1000);
            ms = LoadAndWait(n[1], true);
            Check(ms >= 5000 && ms < 8000, "does not wait for a player who plays on, " + T(ms) + " ms");

            n = Lobby(3, 12);
            n[0].SendReliable(10);
            World.Run(100);
            n[2].Leave();
            ms = LoadAndWait(n[1]);
            Check(ms >= 0 && ms < 2000, "does not wait for a player who leaves, " + T(ms) + " ms");

            n = Lobby(2, 13);
            n[0].Leave();
            ms = LoadAndWait(n[1]);
            Check(ms >= 0 && ms < 2000 && n[1].State == Node.Ended, "does not wait in a session that ends, " + T(ms) + " ms");

            n = Lobby(2, 14);
            ending = true;
            ms = LoadAndWait(n[1]);
            Check(ms >= 0 && ms < 100, "does not keep a game that is ending, " + T(ms) + " ms");
            Check(n[1].Session.RemoteGamers.Count == 1, "the game itself still sees the other player");
        }

        private static void BadNetwork()
        {
            for (int seed = 1; seed <= 6; seed++)
            {
                Node[] n = Lobby(4, seed);
                World.Loss = 5 * seed;
                World.Duplicate = 20;
                World.MaxDelayMs = 20 * seed;
                StartTraffic(n);
                World.Run(60000);
                CheckTraffic(n);
                CheckTogether(n, 4);
            }
        }

        private static void BadNetworkJoining()
        {
            int failed = 0;
            for (int seed = 1; seed <= 40; seed++)
            {
                World.Reset(seed);
                World.Loss = 10;
                World.Duplicate = 20;
                World.MaxDelayMs = 60;
                Node[] n = new Node[4];
                for (int i = 0; i < 4; i++) n[i] = new Node("p" + T(i));
                n[0].Host();
                for (int i = 1; i < 4; i++) n[i].QuickMatch();
                World.Run(12000);
                bool all = true;
                for (int i = 0; i < 4; i++) if (!n[i].InSession || n[i].Players != 4) all = false;
                if (all) CheckTogether(n, 4); else failed++;
            }
            Check(failed == 0, T(failed) + " of 40 lobbies did not fill at 10% loss");
        }

        // ---- stalls

        private static void StallOneSide()
        {
            for (int who = 0; who < 2; who++)
            {
                Node[] n = Lobby(3, 10 + who);
                StartTraffic(n);
                World.Run(3000);
                n[who].Stall(25000);
                World.Run(25000);
                for (int i = 0; i < 3; i++) n[i].Traffic = false;
                CheckTogether(n, 3);
                long from = World.Now;
                Check(World.RunUntil(delegate { return CaughtUp(n); }, 30000), "everything arrives after the stall");
                long took = (World.Now - from) / World.Ms;
                Note((who == 0 ? "host" : "client") + " stalled 25 s: up to date again after " + T(took) + " ms");
                Check(took < 1500, "catching up takes " + T(took) + " ms");
                for (int i = 0; i < 3; i++) Check(n[i].Error.Length == 0, n[i].Error);
            }
        }

        private static void StallBothSides()
        {
            for (int seed = 1; seed <= 5; seed++)
            {
                Node[] n = Lobby(2, 20 + seed);
                World.Loss = 5;
                StartTraffic(n);
                World.Run(2000);
                n[0].Stall(25000);
                World.Run(300 * (seed - 1));
                n[1].Stall(10000 + 4000 * seed);
                World.Run(34000);
                CheckTraffic(n);
                CheckTogether(n, 2);
            }
        }

        private static void StallEveryone()
        {
            // time in which a machine could not listen says nothing about the others
            for (int seed = 1; seed <= 5; seed++)
            {
                Node[] n = Lobby(3, 30 + seed);
                World.Run(1000);
                for (int i = 0; i < 3; i++) n[i].Stall(35000 + 1000 * i);
                World.Run(1000);
                for (int i = 0; i < 3; i++) { n[i].Inbox.Clear(); n[i].InboxBytes = 0; }      // the last packets were lost
                World.Run(34000);
                World.Run(5000);
                CheckTogether(n, 3);
            }
        }

        private static void DroppedClientLearns()
        {
            Node[] n = Lobby(3, 40);
            n[1].Stall(33000);
            World.Run(32000);
            Check(n[0].Players == 2, "the host gives up on a machine that is silent for 32 s");
            Check(World.RunUntil(delegate { return n[1].State == Node.Ended; }, 5000), "the dropped machine learns it within 5 s of waking up");
        }

        // ---- leaving

        private static void Quit()
        {
            for (int playing = 0; playing < 2; playing++)
            {
                Node[] n = Lobby(4, 50 + playing);
                if (playing == 1) { n[0].StartGame(); StartTraffic(n); World.Run(2000); }
                n[2].Leave();
                n[2].Alive = false;
                World.Run(300);
                CheckTogether(n, 3);
                Check(n[0].Left == 1 && n[1].Left == 1 && n[3].Left == 1, "everyone gets one GamerLeft");
                World.Run(2000);
                CheckTraffic(n);
            }
        }

        private static void HostQuits()
        {
            for (int loss = 0; loss <= 90; loss += 90)
            {
                Node[] n = Lobby(4, 60 + loss);
                StartTraffic(n);
                World.Run(1000);
                World.Loss = loss;
                n[0].Leave();
                n[0].Alive = false;
                World.Loss = 0;
                World.Run(loss == 0 ? 300 : 31000);
                for (int i = 1; i < 4; i++)
                {
                    Check(n[i].State == Node.Ended, n[i].Name + " is told that the session ended");
                    Check(loss != 0 || n[i].EndReason == NetworkSessionEndReason.HostEndedSession, "the reason");
                }
            }
        }

        private static void HostRestarts()
        {
            Node[] n = Lobby(2, 65);
            StartTraffic(n);
            World.Run(1000);
            n[0].Crash();
            World.Run(5000);
            n[0].Restart();
            n[0].Host();
            Check(World.RunUntil(delegate { return n[1].State == Node.Ended; }, 5000), "the client of a restarted host learns that its session is gone");
            Check(n[0].Players == 1, "the new session is empty");
        }

        private static void CrashTimesOut()
        {
            Node[] n = Lobby(3, 70);
            StartTraffic(n);
            World.Run(1000);
            n[1].Crash();
            World.Run(25000);
            Check(n[0].Players == 3, "25 s of silence is allowed");
            World.Run(8000);
            CheckTogether(n, 2);
            World.Run(1000);
            for (int i = 0; i < 3; i++) Check(n[i].Error.Length == 0, n[i].Error);
        }

        private static void CrashAndRejoin()
        {
            Node[] n = Lobby(4, 75);
            n[1].Crash();
            World.Run(6000);
            n[1].Restart();
            n[1].QuickMatch();
            World.Run(5000);
            CheckTogether(n, 4);
            Check(n[1].State == Node.Client, "a restarted player is back in its own place in a full lobby");
            World.Run(1000);
            for (int i = 0; i < 4; i++) Check(n[i].Error.Length == 0, n[i].Error);
        }

        private static void RejoinRepeatedly()
        {
            Node[] n = Lobby(3, 80);
            World.Loss = 10;
            World.Duplicate = 30;
            World.MaxDelayMs = 100;
            for (int round = 0; round < 25; round++)
            {
                int who = 1 + round % 2;
                n[who].Leave();
                World.Run(World.Random.Next(400));
                n[who].QuickMatch();
                World.Run(9000);
                if (n[who].State == Node.Failed || !n[who].InSession) { Check(false, "round " + T(round) + ": did not rejoin"); return; }
                CheckTogether(n, 3);
                if (failures > 0) { Note("in round " + T(round)); return; }
            }
        }

        private static void LateAccept()
        {
            Node[] n = Lobby(2, 85);
            Node late = new Node("late");
            late.QuickMatch();
            World.RunUntil(delegate { return late.State == Node.Joining; }, 5000);
            n[0].Stall(8000);
            World.Run(7500);
            Check(late.State == Node.Failed, "joining gives up while the host does not answer");
            World.Run(3000);
            Check(n[0].Players == 2 && n[1].Players == 2, "the player who gave up is not in the session: " + Roster(n[0]));
        }

        private static void AbandonedJoin()
        {
            // the player goes back to the menu before the answer is there
            Node[] n = Lobby(2, 87);
            Node c = new Node("c");
            c.QuickMatch();
            World.RunUntil(delegate { return c.State == Node.Joining; }, 5000);
            World.Step();
            c.State = Node.Idle;
            World.Run(10000);
            Check(n[0].Players == 2 && n[1].Players == 2, "a player who never took part is gone after 10 s");
        }

        private static void OldJoin()
        {
            Node[] n = Lobby(2, 90);
            Node c = new Node("c");
            Packet join = null;
            World.Filter = delegate (Packet p) { if (p.Data[4] == 3 && p.FromIp == c.Ip) join = p; return true; };
            c.QuickMatch();
            World.RunUntil(delegate { return c.State == Node.Client; }, 8000);
            World.Run(200);
            c.Leave();
            World.Run(200);
            Check(n[0].Players == 2, "c left");
            join.Due = World.Now;
            World.Flying.Add(join);          // a duplicate that took longer
            World.Run(1000);
            Check(n[0].Players == 2, "an old Join does not bring a player back who left: " + Roster(n[0]));
        }

        // ---- searching at the same time

        private static void QuickMatchTogether()
        {
            int apart = 0, total = 0;
            for (int players = 2; players <= 4; players++)
                for (int seed = 1; seed <= 60; seed++)
                {
                    World.Reset(seed * 7 + players);
                    Node[] n = new Node[players];
                    long[] start = new long[players];
                    for (int i = 0; i < players; i++)
                    {
                        n[i] = new Node("p" + T(i));
                        start[i] = World.Now + World.Random.Next(seed % 3 == 0 ? 50 : 2000) * World.Ms;
                    }
                    long end = World.Now + 14000 * World.Ms;
                    while (World.Now < end)
                    {
                        for (int i = 0; i < players; i++) if (start[i] != 0 && World.Now >= start[i]) { start[i] = 0; n[i].QuickMatch(); }
                        World.Step();
                    }
                    total++;
                    for (int i = 0; i < players; i++) if (n[i].Players != players || !n[i].InSession) { apart++; break; }
                }
            Note(T(total - apart) + " of " + T(total) + " groups ended up in one session");
            Check(apart == 0, T(apart) + " groups were split");
        }

        // ---- unusual contents

        private static void EqualNames()
        {
            World.Reset(100);
            Node[] n = new Node[4];
            for (int i = 0; i < 4; i++) n[i] = new Node("ABCDEFGHIJKLMNOPQRST");      // 20, the longest allowed
            n[0].Host();
            for (int i = 1; i < 4; i++)
            {
                n[i].QuickMatch();
                World.Run(5000);
            }
            CheckTogether(n, 4);
            for (int a = 0; a < 4 && n[0].Players == 4; a++)
                for (int b = 0; b < a; b++) Check(n[0].Session.AllGamers[a].Gamertag != n[0].Session.AllGamers[b].Gamertag, "names are unique");
        }

        private static void EmptyAndLong()
        {
            Node[] n = Lobby(3, 105);
            World.Loss = 10;
            for (int i = 0; i < 3; i++)
            {
                n[i].SendReliable(200000);
                n[i].SendReliable(0);
            }
            PacketWriter w = new PacketWriter();
            Native.Node = n[1];
            n[1].Session.LocalGamers[0].SendData(w, SendDataOptions.Reliable);
            n[1].Session.LocalGamers[0].SendData(w, SendDataOptions.None);
            Native.Node = null;
            long from = World.Now;
            CheckTraffic(n);
            Note("3 x 200 KB to everyone in " + T((World.Now - from) / World.Ms) + " ms");
            CheckTogether(n, 3);
        }

        private static void TooLong()
        {
            Node[] n = Lobby(2, 110);
            bool thrown = false;
            try { n[1].SendReliable(300000); } catch (Exception) { thrown = true; Native.Node = null; n[1].SentReliable--; }
            World.Run(3000);
            Check(thrown, "sending a message above the limit is refused where it is sent");
            n[1].SendReliable(10);
            CheckTraffic(n);
        }

        // ---- packets from elsewhere

        private static void HugeString()
        {
            Node[] n = Lobby(2, 120);
            StartTraffic(n);
            Watch(n[0]);
            World.Run(1000);
            Node enemy = new Node("enemy");
            byte[] d = Header(3, 4 + 1 + 1 + 5);      // Join: nonce, count, player, a name of 2^31 - 1 bytes
            d[13] = 1;
            d[15] = d[16] = d[17] = d[18] = 0xFF;
            d[19] = 0x07;
            long before = GC.GetTotalMemory(true);
            Inject(enemy, n[0], d);
            World.Step();
            long used = GC.GetTotalMemory(false) - before;
            Check(used < 4000000, "one 20 byte packet makes the host allocate " + T(used / 1000000) + " MB (the PS3 has 213)");
            World.Run(500);
            CheckTraffic(n);
        }

        private static void Spoofed()
        {
            // someone who knows the session id (Found tells everybody) and forges the sender's address
            Node[] n = Lobby(3, 125);
            StartTraffic(n);
            Watch(n[0]);
            World.Run(500);
            World.Filter = null;
            for (int from = 0; from < 2; from++)
            {
                Node a = n[from], b = n[1 - from];
                Inject(a, b, Header(6, 0));
                byte[] leave = Header(6, 8);
                Put(leave, 9, 12345);
                Inject(a, b, leave);
                byte[] accept = Header(4, 30);
                Inject(a, b, accept);
                Inject(a, b, Header(5, 4));
                for (int k = 0; k < 40; k++)
                {
                    int body = Body;
                    byte[] d = Header(7, body - 9 + 13 + 20);
                    if (body > 9) Put(d, 9, (uint)(k * 99991));
                    Put(d, body, (uint)(1 << (k % 31)));                    // acknowledges what was never sent
                    Put(d, body + 4, 0xFFFFFFFFu);
                    d[body + 8] = (byte)(k % 5);
                    Put(d, body + 9, (uint)World.Random.Next(200000));
                    Inject(a, b, d);
                }
                World.Run(1000);
            }
            CheckTogether(n, 3);
            CheckTraffic(n);
        }

        private static void FarAheadAcknowledgement()
        {
            // from the real machine (a defect there), so no token can help
            Node[] n = Lobby(2, 130);
            StartTraffic(n);
            Watch(n[1]);
            World.Run(1000);
            uint[] acks = { 0x7FFFFFFF, 0xFFFFFFFF, 0x80000000, 1000000 };
            for (int i = 0; i < acks.Length; i++)
            {
                byte[] d = new byte[Body + 13];
                Array.Copy(lastData, d, d.Length);
                Put(d, Body, acks[i]);
                Put(d, Body + 4, 0xFFFFFFFFu);
                d[Body + 8] = 0;
                World.Filter = null;
                World.Loss = 60;      // so that some parts are waiting to be acknowledged
                World.Run(300);
                World.Loss = 0;
                Inject(n[1], n[0], d);
                World.Run(300);
            }
            CheckTraffic(n);
            CheckTogether(n, 2);
        }

        private static void BrokenJoin()
        {
            Node[] n = Lobby(3, 135);
            StartTraffic(n);
            Watch(n[0]);
            World.Run(500);
            World.Filter = null;
            byte[] d = Header(3, 5);      // Join without the players it announces
            d[9] = 99;
            d[13] = 2;
            Inject(n[1], n[0], d);
            World.Run(500);
            CheckTogether(n, 3);
            CheckTraffic(n);
        }

        private static void Flood()
        {
            Node[] n = Lobby(2, 140);
            StartTraffic(n);
            Watch(n[0]);
            World.Run(500);
            byte[][] floods = { new byte[40], Header(7, 30), Header(1, 9) };
            for (int i = 0; i < floods.Length; i++)
            {
                for (int k = 0; k < 2; k++)
                {
                    n[k].Flood = floods[i];
                    n[k].FloodReads = 0;
                    World.Step();
                    Check(n[k].FloodReads < 5000, "one frame reads " + T(n[k].FloodReads) + " packets");
                    n[k].Flood = null;
                    n[k].Error = "";
                }
            }
            Node c = new Node("c");
            c.Flood = floods[0];
            c.QuickMatch();
            try { World.Run(200); } catch (Exception e) { Check(false, "searching: " + e.Message); }
            c.Alive = false;
            CheckTraffic(n);
        }

        private static void Fuzz()
        {
            int lines = Native.LogLines;
            for (int seed = 1; seed <= 8; seed++)
            {
                Node[] n = Lobby(3, 150 + seed);
                Node enemy = new Node("enemy");
                StartTraffic(n);
                Watch(n[1]);
                World.Run(500);
                World.Filter = null;
                for (int round = 0; round < 2000; round++)
                {
                    byte[] d;
                    int how = World.Random.Next(3);
                    if (how == 0) { d = new byte[World.Random.Next(200)]; for (int i = 0; i < d.Length; i++) d[i] = (byte)World.Random.Next(256); }
                    else
                    {
                        int length = Math.Min(9 + World.Random.Next(40), lastData.Length);
                        d = new byte[length];
                        Array.Copy(lastData, d, how == 1 ? 9 : length);
                        for (int i = 9; i < length; i++) if (how == 1 || World.Random.Next(8) == 0) d[i] = (byte)World.Random.Next(256);
                        if (length > 4 && how == 1) d[4] = (byte)World.Random.Next(9);
                        if (d[4] == 6 && how == 2) d[4] = 7;
                    }
                    Inject(World.Random.Next(4) == 0 && how == 0 ? n[1] : enemy, n[World.Random.Next(3)], d);
                    if (round % 10 == 0) World.Step();
                }
                World.Run(2000);
                for (int i = 0; i < 3; i++) { Check(n[i].InSession, n[i].Name + " stays in the session"); Check(n[i].Error.Length == 0, n[i].Error); }
                // random Join packets can be valid, so strangers may have joined; the three must agree
                string r = Roster(n[0]);
                Check(r == Roster(n[1]) && r == Roster(n[2]), "the player lists agree");
                Check(r.IndexOf("=p0 ") >= 0 && r.IndexOf("=p1 ") >= 0 && r.IndexOf("=p2 ") >= 0, "nobody was pushed out: " + r);
                CheckTraffic(n);
            }
            lines = Native.LogLines - lines;
            Note(T(lines) + " log lines");
            Check(lines < 2000, "16000 bad packets write " + T(lines) + " log lines");
        }

        /// <summary>Random contents behind a valid token: from a client to the host, then from the host to a client.</summary>
        private static void FuzzByPlayer()
        {
            for (int seed = 1; seed <= 8; seed++)
            {
                Node[] n = Lobby(3, 250 + seed);
                int bad = seed % 2 == 0 ? 2 : 0, victim = seed % 2 == 0 ? 0 : 1;
                byte[] real = null;
                World.Filter = delegate (Packet p) { if (p.Data[4] == 7 && p.FromIp == n[bad].Ip && p.ToIp == n[victim].Ip) real = p.Data; return true; };
                StartTraffic(n);
                World.Run(500);
                World.Filter = null;
                long before = GC.GetTotalMemory(true);
                int number = 0;
                for (int i = 0; i < 4; i++) number |= real[13 + i] << (8 * i);      // what the bad one expects: close to the victim's numbers
                for (int round = 0; round < 6000; round++)
                {
                    byte[] d = new byte[26 + World.Random.Next(round % 50 == 0 ? 1100 : 60)];
                    for (int i = 13; i < d.Length; i++) d[i] = (byte)World.Random.Next(256);
                    Array.Copy(real, d, 13);
                    d[21] = (byte)World.Random.Next(5);
                    if (World.Random.Next(4) != 0) Put(d, 13, (uint)(number + World.Random.Next(100) - 50));
                    if (World.Random.Next(4) != 0) Put(d, 22, (uint)World.Random.Next(1000));
                    if (d.Length > 29 && World.Random.Next(4) != 0)
                    {
                        d[26] = (byte)(1 + World.Random.Next(5));      // a message of the session
                        d[27] = (byte)World.Random.Next(5);
                        d[28] = (byte)World.Random.Next(5);
                        d[29] = (byte)World.Random.Next(5);
                    }
                    Inject(n[bad], n[victim], d);
                    if (round % 10 == 0) World.Step();
                }
                World.Run(1000);
                long used = GC.GetTotalMemory(true) - before;
                Check(used < 20000000, "the memory in use grew by " + T(used / 1000000) + " MB");
                for (int i = 0; i < 3; i++) Check(n[i].Error.IndexOf("threw") < 0 && n[i].Error.IndexOf("ended") < 0, n[i].Error);
                if (bad == 2) Check(n[0].InSession && n[1].InSession, "the others keep playing");
            }
        }

        private static void SearchAnswers()
        {
            World.Reset(170);
            Node c = new Node("c"), enemy = new Node("enemy");
            byte[] find = null;
            World.Filter = delegate (Packet p) { if (p.Data[4] == 1 && p.ToIp == enemy.Ip) find = p.Data; return true; };
            c.QuickMatch();
            World.Run(100);
            World.Filter = null;
            for (int k = 0; k < 5000; k++)
            {
                byte[] d = new byte[40];
                Array.Copy(find, d, 17);
                d[4] = 2;
                for (int i = 17; i < d.Length; i++) d[i] = (byte)World.Random.Next(256);
                d[22] = (byte)World.Random.Next(6);
                World.Send(enemy.Ip, enemy.Port, c.Ip, c.Port, d, d.Length);
                if (k % 100 == 0) World.Step();
            }
            long from = World.Now;
            World.RunUntil(delegate { return c.State != Node.Finding; }, 3000);
            Check(c.State == Node.Probing || c.State == Node.Hosting, "the search ends");
            World.Run(9000);
            Check(c.State == Node.Failed || c.State == Node.Hosting, "a session that does not exist cannot be joined");
        }

        // ---- a player whose messages are well formed for the session, but not for the game

        private static void GameMessage()
        {
            Node[] n = Lobby(3, 180);
            StartTraffic(n);
            World.Run(300);
            n[2].SendBadIndex(200);
            n[2].SendBadIndex(-1);
            World.Run(500);
            Check(n[0].Recovered == 2 && n[1].Recovered == 2, "both others go on after a bad message");
            CheckTogether(n, 3);
            CheckTraffic(n);
            for (int i = 0; i < 40; i++) n[2].SendBadIndex(4);
            World.Run(1000);
            Check(n[2].State == Node.Ended, "the host drops a player who goes on");
            CheckTogether(new Node[] { n[0], n[1] }, 2);
            n[0].Traffic = n[1].Traffic = true;
            World.Run(500);
            CheckTraffic(new Node[] { n[0], n[1] });
        }

        private static void GameMessageOfHost()
        {
            Node[] n = Lobby(3, 185);
            for (int i = 0; i < 40; i++) n[0].SendBadIndex(4);
            World.Run(1000);
            for (int i = 1; i < 3; i++)
                Check(n[i].State == Node.Ended && n[i].Error.Length == 0, n[i].Name + " leaves such a host and goes on: " + n[i].Error);
        }

        private static void GameState()
        {
            for (int who = 0; who < 2; who++)
            {
                Node[] n = Lobby(2, 190 + who);
                n[who].Broken = true;
                World.Run(1000);
                Check(n[who].State == Node.Ended && n[who].Error.Length == 0, n[who].Name + " ends the session and goes on: " + n[who].Error);
                Check(n[1 - who].State == Node.Ended || n[1 - who].Players == 1, "the other one learns of it");
                World.Run(6000);
                Native.Node = n[who];
                NetworkSession.current = n[who].Session;
                Check(!NetworkSession.Recover(new Exception("x")), "an exception long after the session is the game's own");
                Native.Node = null;
            }
        }

        private static void OwnException()
        {
            World.Reset(195);
            Node a = new Node("a");
            a.Host();
            a.Broken = true;
            World.Run(100);
            Check(a.Recovered == 0 && a.Error.Length > 0, "without other players an exception is not hidden");
        }

        private static void NoAcknowledgements()
        {
            Node[] n = Lobby(3, 200);
            World.Filter = delegate (Packet p)
            {
                if (p.FromIp == n[2].Ip && p.Data[4] == 7) { Put(p.Data, 13, 0); Put(p.Data, 17, 0); }
                return true;
            };
            long before = GC.GetTotalMemory(true);
            for (int i = 0; i < 100; i++) { n[1].SendReliable(200000); World.Run(300); }
            long used = GC.GetTotalMemory(true) - before;
            Check(n[0].Players == 2 && n[2].State == Node.Ended, "a player who acknowledges nothing is dropped");
            Check(used < 12000000, "the memory in use grew by " + T(used / 1000000) + " MB");
            CheckTraffic(new Node[] { n[0], n[1] });
        }

        private static byte[] JoinPacket(uint nonce, string name)
        {
            PacketWriter w = new PacketWriter();
            w.Write(Header(3, 0));
            w.Write(nonce);
            w.Write((byte)1);
            w.Write((byte)0);
            w.Write(name);
            return w.ToArray();
        }

        private static void JoinFlood()
        {
            Node[] n = Lobby(2, 205);
            Watch(n[0]);
            World.Run(1000);
            World.Filter = null;
            StartTraffic(n);
            n[0].Session.AllowJoinInProgress = true;
            int lines = Native.LogLines, joined = n[1].Joined;
            for (uint k = 1; k <= 6000; k++)
            {
                byte[] join = JoinPacket(k, "x"), leave = Header(6, 4);
                Put(leave, 9, k);
                World.Send(0x0A0000FEu, 5000 + (int)k, n[0].Ip, n[0].Port, join, join.Length);
                World.Send(0x0A0000FEu, 5000 + (int)k, n[0].Ip, n[0].Port, leave, leave.Length);
                if (k % 20 == 0) World.Step();
            }
            World.Run(1000);
            Check(n[1].Joined - joined <= 60, T(n[1].Joined - joined) + " strangers came and went in 5 s");
            Check(Native.LogLines - lines < 200, T(Native.LogLines - lines) + " log lines");
            CheckTraffic(n);
            byte[] bad = JoinPacket(99999, "a~b");
            World.Send(0x0A0000FEu, 5000, n[0].Ip, n[0].Port, bad, bad.Length);
            World.Run(500);
            CheckTogether(n, 2);
        }

        private static void HostileHost()
        {
            for (int maxGamers = 4; maxGamers <= 255; maxGamers += 251)
            {
                World.Reset(210);
                Node c = new Node("c"), enemy = new Node("enemy");
                int most = maxGamers;
                World.Filter = delegate (Packet p)
                {
                    if (p.FromIp != c.Ip || p.ToIp != enemy.Ip || (p.Data[4] != 1 && p.Data[4] != 3)) return true;
                    PacketWriter w = new PacketWriter();
                    w.Write(p.Data, 0, 9);
                    byte[] d;
                    if (p.Data[4] == 1)
                    {
                        w.Write(p.Data, 9, 8);          // time
                        w.Write(777u);
                        w.Write((byte)1);
                        w.Write("enemy");
                        w.Write(p.Data, 17, p.Data.Length - 17);
                        d = w.ToArray();
                        d[4] = 2;
                    }
                    else
                    {
                        w.Write(p.Data, 9, 4);          // token
                        w.Write((byte)2);
                        w.Write((byte)most);
                        w.Write((byte)0);
                        w.Write((byte)60);
                        for (int i = 0; i < 60; i++) { w.Write((byte)(i + 1)); w.Write((byte)(i == 0 ? 2 : 1)); w.Write((byte)0); w.Write("g" + T(i)); }
                        d = w.ToArray();
                        d[4] = 4;
                    }
                    World.Send(enemy.Ip, enemy.Port, c.Ip, c.Port, d, d.Length);
                    return true;
                };
                c.QuickMatch();
                World.Run(4000);
                if (most == 4) Check(c.State == Node.Client && c.Players == 4, "60 players in a session for 4: " + T(c.Players));
                else Check(c.State != Node.Client, "a session for 255 players is refused");
            }
        }

        private static void Tokens()
        {
            World.Reset(215);
            Node host = new Node("host"), c = new Node("c");
            host.Host();
            uint find = 0, token = 0;
            World.Filter = delegate (Packet p)
            {
                if (p.FromIp != c.Ip) return true;
                if (p.Data[4] == 1) find = Get(p.Data, 5);
                if (p.Data[4] == 3) token = Get(p.Data, 9);
                return true;
            };
            c.QuickMatch();
            Check(World.RunUntil(delegate { return c.State == Node.Client; }, 8000), "c joins");
            uint next = find;
            for (int i = 0; i < 1000; i++)
            {
                next ^= next << 13;
                next ^= next >> 17;
                next ^= next << 5;
                if (next == token) { Check(false, "the token follows from the search that everybody on the network sees"); return; }
            }
        }
        private static uint Get(byte[] d, int at) { return (uint)(d[at] | (d[at + 1] << 8) | (d[at + 2] << 16) | (d[at + 3] << 24)); }

        private static void FileNames()
        {
            // another player names the level to load; the game adds a folder and an extension
            using (FileStream f = File.Create("level.txt")) f.WriteByte(1);
            Check(File.Exists("level.txt") && File.Exists("./x/../level.txt"), "ordinary names work");
            Check(!File.Exists("level.txt\0.zax"), "a NUL does not cut off the extension");
            Check(!File.Exists("../netplay/level.txt") && !File.Exists("x\\..\\..\\netplay\\level.txt"), "no way out of the title folder");
            bool thrown = false;
            try { File.OpenRead("x/../../netplay/level.txt").Close(); } catch (IOException) { thrown = true; }
            Check(thrown, "opening such a file is an ordinary error");
        }
    }
}
