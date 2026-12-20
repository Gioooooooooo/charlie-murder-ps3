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
            Add("crypto_published_vectors", CryptoVectors);
            Add("crypto_counters_and_window", Counters);
            Add("crypto_nothing_readable_on_the_wire", NothingReadable);
            Add("crypto_keys_are_fresh_and_wiped", FreshKeys);
            Add("crypto_altered_bytes", AlteredBytes);
            Add("crypto_replay", Replay);
            Add("crypto_reflection_and_other_sessions", WrongPlace);
            Add("crypto_forged_address", ForgedAddress);
            Add("crypto_forged_refusal", ForgedRefusal);
            Add("crypto_copied_join", CopiedJoin);
            Add("crypto_flushed_cancels", FlushedCancels);
            Add("hostile_players_leave_no_memory", DroppedMemory);
            Add("crypto_room_key", RoomKey);
            Add("crypto_wrong_room_key", WrongRoomKey);
            Add("crypto_no_random_numbers", NoRandomNumbers);
            RulesTests.AddTo(Add);
            JoinTests.AddTo(Add);
            RelayTests.AddTo(Add);
            QuickMatchTests.AddTo(Add);
            if (args.Length > 2 && args[0] == "live") { RelayTests.Live(args); return failures == 0 ? 0 : 1; }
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
        internal static void StartTraffic(Node[] n) { for (int i = 0; i < n.Length; i++) n[i].Traffic = true; }
        internal static bool CaughtUp(Node[] n)
        {
            for (int a = 0; a < n.Length; a++)
                for (int b = 0; b < n.Length; b++)
                    if (a != b && n[a].Alive && n[b].Alive && n[a].HeardFrom(n[b]).Reliable != n[b].SentReliable) return false;
            return true;
        }
        /// <summary>Everyone stops talking; everything reliable must then arrive.</summary>
        internal static void CheckTraffic(Node[] n)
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
        internal static void Inject(Node from, Node to, byte[] data) { World.Send(from.Ip, from.Port, to.Ip, to.Port, data, data.Length); }
        private static byte[] Header(int type, int extra)
        {
            byte[] d = new byte[9 + extra];
            Array.Copy(lastData, d, 9);      // magic and session id
            d[4] = (byte)type;
            return d;
        }
        private static void Put(byte[] d, int at, uint v) { for (int i = 0; i < 4; i++) d[at + i] = (byte)(v >> (8 * i)); }
        private static NetConnection Link(Node from, Node to)
        {
            List<NetConnection> l = from.Session.connections;
            for (int i = 0; i < l.Count; i++) if (l[i].Ip == to.Ip && l[i].Port == to.Port) return l[i];
            return null;
        }
        /// <summary>What a player's own program can send if it was changed: anything, in a genuine packet.</summary>
        private static byte[] Genuine(Node from, Node to, byte[] text)
        {
            NetConnection c = Link(from, to);
            PacketWriter w = c.Begin(NetPacketType.Data);
            w.Write(text);
            return c.Seal(w);
        }
        internal static byte[] JoinText(params object[] parts)
        {
            PacketWriter w = new PacketWriter();
            w.Write(new byte[16]);
            for (int i = 0; i < parts.Length; i++)
                if (parts[i] is string) w.Write((string)parts[i]); else w.Write((byte)(int)parts[i]);
            return w.ToArray();
        }
        /// <summary>A Join as a changed program can make it for a session that it has found.</summary>
        internal static NetJoining Joining(Node host, byte[] text)
        {
            NetHosting h = host.Session.hosting;
            NetJoining j = NetJoining.Create(h.Session, h.SessionKey, h.Room);
            j.Write(text);
            return j;
        }
        internal static byte[] Altered(byte[] d, int at, int change)
        {
            byte[] a = new byte[d.Length];
            Array.Copy(d, a, d.Length);
            a[at] ^= (byte)change;
            return a;
        }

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
            byte[] d = Joining(n[0], JoinText(1, 0, 255, 255, 255, 255, 7)).Join;      // count, player, a name of 2^31 - 1 bytes
            n[0].Session.joins = 0;
            long before = GC.GetTotalMemory(true);
            Inject(enemy, n[0], d);
            World.Step();
            long used = GC.GetTotalMemory(false) - before;
            Check(n[0].Session.joins == 1, "the host has read it");
            Check(used < 4000000, "one 200 byte packet makes the host allocate " + T(used / 1000000) + " MB (the PS3 has 213)");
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
                for (int type = 0; type < 12; type++)
                {
                    for (int size = 0; size < 60; size += 4) Inject(a, b, Header(type, size));
                    byte[] token = Header(type, 8 + 16);      // the token can be read in every packet
                    Array.Copy(lastData, 9, token, 9, 8);
                    Inject(a, b, token);
                }
                for (int k = 0; k < 40; k++)
                {
                    byte[] d = Header(7, 16 + 13 + 20 + 16);
                    Array.Copy(lastData, 9, d, 9, 8);
                    Put(d, 17, (uint)World.Random.Next(200000));
                    for (int i = 25; i < d.Length; i++) d[i] = (byte)World.Random.Next(k % 2 == 0 ? 1 : 256);
                    Inject(a, b, d);
                }
                World.Run(1000);
            }
            CheckTogether(n, 3);
            CheckTraffic(n);
        }

        private static void FarAheadAcknowledgement()
        {
            // from the real machine (a defect there), so no key can help
            Node[] n = Lobby(2, 130);
            StartTraffic(n);
            World.Run(1000);
            uint[] acks = { 0x7FFFFFFF, 0xFFFFFFFF, 0x80000000, 1000000 };
            for (int i = 0; i < acks.Length; i++)
            {
                byte[] d = new byte[13];
                Put(d, 0, acks[i]);
                Put(d, 4, 0xFFFFFFFFu);
                World.Loss = 60;      // so that some parts are waiting to be acknowledged
                World.Run(300);
                World.Loss = 0;
                Inject(n[1], n[0], Genuine(n[1], n[0], d));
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
            Node enemy = new Node("enemy");
            byte[][] texts = { JoinText(99), JoinText(0), JoinText(2, 0, "x", 1, "a~b"), JoinText(1, 0, "") };
            for (int i = 0; i < texts.Length; i++)
            {
                byte[] d = Joining(n[0], texts[i]).Join;
                Inject(enemy, n[0], d);
                World.Run(1100);
                // the same with the address of a player in the session
                Link(n[0], n[1]).Contested = 0;
                for (int k = 0; k < 2; k++)
                {
                    n[0].Session.joins = 0;
                    Inject(n[1], n[0], Joining(n[0], texts[i]).Join);
                    World.Run(100);
                    if (k == 0) World.Run(2000);
                }
                Check(n[0].Session.joins == 1, "the host has read it");
            }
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
            byte[][] floods = { new byte[40], Header(7, 60), Header(1, 2), Altered(Joining(n[0], JoinText(1, 0, "x")).Join, 50, 1), Header(8, 40), Header(9, 24) };
            floods[1][5] ^= 1;      // another session: answered with Gone
            for (int i = 0; i < floods.Length; i++)
            {
                for (int k = 0; k < 2; k++)
                {
                    n[k].Flood = floods[i];
                    n[k].FloodReads = 0;
                    int sent = World.PacketsSent;
                    World.Step();
                    Check(n[k].FloodReads < 5000, "one frame reads " + T(n[k].FloodReads) + " packets");
                    Check(World.PacketsSent - sent < 200, "one frame answers with " + T(World.PacketsSent - sent) + " packets");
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
                        int length = World.Random.Next(2) == 0 ? lastData.Length : Math.Min(9 + World.Random.Next(40), lastData.Length);
                        d = new byte[length];
                        Array.Copy(lastData, d, how == 1 ? 9 : length);
                        for (int i = 9; i < length; i++) if (how == 1 || World.Random.Next(8) == 0) d[i] = (byte)World.Random.Next(256);
                        if (length > 4 && how == 1) d[4] = (byte)World.Random.Next(12);
                    }
                    Inject(World.Random.Next(4) == 0 && how == 0 ? n[1] : enemy, n[World.Random.Next(3)], d);
                    if (round % 10 == 0) World.Step();
                }
                World.Run(2000);
                for (int i = 0; i < 3; i++) { Check(n[i].InSession, n[i].Name + " stays in the session"); Check(n[i].Error.Length == 0, n[i].Error); }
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
            int packets = 0;
            for (int seed = 1; seed <= 8; seed++)
            {
                Node[] n = Lobby(3, 250 + seed);
                int bad = seed % 2 == 0 ? 2 : 0, victim = seed % 2 == 0 ? 0 : 1;
                StartTraffic(n);
                World.Run(500);
                long before = GC.GetTotalMemory(true);
                int number = Link(n[bad], n[victim]).expected;      // close to the victim's numbers
                for (int round = 0; round < 6000; round++)
                {
                    if (!n[bad].InSession || !n[victim].InSession || Link(n[bad], n[victim]) == null || Link(n[victim], n[bad]) == null) break;
                    byte[] d = new byte[World.Random.Next(20) == 0 ? World.Random.Next(13) : 13 + World.Random.Next(round % 50 == 0 ? 1100 : 60)];
                    for (int i = 0; i < d.Length; i++) d[i] = (byte)World.Random.Next(256);
                    if (d.Length >= 13)
                    {
                        d[8] = (byte)World.Random.Next(5);
                        if (World.Random.Next(4) != 0) Put(d, 0, (uint)(number + World.Random.Next(100) - 50));
                        if (World.Random.Next(4) != 0) Put(d, 9, (uint)World.Random.Next(1000));
                    }
                    if (d.Length > 16 && World.Random.Next(4) != 0)
                    {
                        d[13] = (byte)(1 + World.Random.Next(5));      // a message of the session
                        d[14] = (byte)World.Random.Next(5);
                        d[15] = (byte)World.Random.Next(5);
                        d[16] = (byte)World.Random.Next(5);
                    }
                    packets++;
                    Inject(n[bad], n[victim], Genuine(n[bad], n[victim], d));
                    if (round % 10 == 0) World.Step();
                }
                World.Run(1000);
                long used = GC.GetTotalMemory(true) - before;
                Check(used < 20000000, "the memory in use grew by " + T(used / 1000000) + " MB");
                for (int i = 0; i < 3; i++) Check(n[i].Error.IndexOf("threw") < 0 && n[i].Error.IndexOf("ended") < 0, n[i].Error);
                if (bad == 2) Check(n[0].InSession && n[1].InSession, "the others keep playing");
            }
            Note(T(packets) + " packets before the sessions ended");
            Check(packets > 10000, "enough of them arrive");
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
                // Found: round, session, key, properties
                byte[] d = new byte[k % 2 == 0 ? find.Length + 36 : 40 + World.Random.Next(40)];
                for (int i = 0; i < d.Length; i++) d[i] = (byte)World.Random.Next(256);
                Array.Copy(find, d, 10);
                d[4] = 2;
                if (k % 2 == 0) Array.Copy(find, 10, d, 46, find.Length - 10);
                World.Send(enemy.Ip, enemy.Port, c.Ip, c.Port, d, d.Length);
                if (k % 100 == 0) World.Step();
            }
            long from = World.Now;
            World.RunUntil(delegate { return c.State != Node.Finding; }, 3000);
            Check(c.State == Node.Probing || c.State == Node.Hosting, "the search ends");
            Check(c.available != null && c.available.Count > 0, "some of the answers look like sessions");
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
            bool sending = false;
            World.Filter = delegate (Packet p)
            {
                if (p.FromIp != n[2].Ip || p.Data[4] != 7 || sending) return true;
                sending = true;      // one that says that nothing has arrived
                if (Link(n[2], n[0]) != null) Inject(n[2], n[0], Genuine(n[2], n[0], new byte[13]));
                sending = false;
                return false;
            };
            long before = GC.GetTotalMemory(true);
            for (int i = 0; i < 100; i++) { n[1].SendReliable(200000); World.Run(300); }
            long used = GC.GetTotalMemory(true) - before;
            Check(n[0].Players == 2 && n[2].State == Node.Ended, "a player who acknowledges nothing is dropped");
            Check(used < 12000000, "the memory in use grew by " + T(used / 1000000) + " MB");
            CheckTraffic(new Node[] { n[0], n[1] });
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
                NetJoining j = Joining(n[0], JoinText(1, 0, "x"));
                byte[] join = j.Join, leave = j.Cancel();
                World.Send(0x0A0000FEu, 5000 + (int)k, n[0].Ip, n[0].Port, join, join.Length);
                World.Send(0x0A0000FEu, 5000 + (int)k, n[0].Ip, n[0].Port, leave, leave.Length);
                if (k % 20 == 0) World.Step();
            }
            World.Run(1000);
            Check(n[1].Joined - joined <= 60, T(n[1].Joined - joined) + " strangers came and went in 5 s");
            Check(Native.LogLines - lines < 200, T(Native.LogLines - lines) + " log lines");
            CheckTraffic(n);
            byte[] bad = Joining(n[0], JoinText(1, 0, "a~b")).Join;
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
                int most = maxGamers, joins = 0;
                NetHosting own = NetHosting.Create(NetCrypto.NoKey);
                World.Filter = delegate (Packet p)
                {
                    if (p.FromIp != c.Ip || p.ToIp != enemy.Ip || (p.Data[4] != 1 && p.Data[4] != 3)) return true;
                    PacketWriter w = new PacketWriter();
                    byte[] d;
                    if (p.Data[4] == 1)
                    {
                        w.Write(p.Data, 0, 10);          // with the round
                        w.Write(own.Session);
                        w.Write(own.SessionKey);
                        w.Write(p.Data, 10, p.Data.Length - 10);
                        d = w.ToArray();
                        d[4] = 2;
                    }
                    else
                    {
                        joins++;
                        w.Write((byte)2);
                        w.Write((byte)most);
                        w.Write((byte)0);
                        w.Write(new byte[16]);
                        w.Write((byte)60);
                        for (int i = 0; i < 60; i++) { w.Write((byte)(i + 1)); w.Write((byte)(i == 0 ? 2 : 1)); w.Write((byte)0); w.Write("g" + T(i)); }
                        NetPacket join = new NetPacket();
                        join.Data = Altered(p.Data, 0, 0);
                        join.Length = p.Data.Length;
                        join.Reader = new PacketReader();
                        own.Accept(own.Open(join), w.ToArray(), NetCrypto.Random(32), out d);
                    }
                    World.Send(enemy.Ip, enemy.Port, c.Ip, c.Port, d, d.Length);
                    return true;
                };
                c.QuickMatch();
                World.Run(4000);
                if (most == 4) Check(c.State == Node.Client && c.Players == 4, "60 players in a session for 4: " + T(c.Players));
                else Check(joins > 0 && c.State == Node.Failed, "a session for 255 players is refused");
            }
        }

        private static void Tokens()
        {
            World.Reset(215);
            Node host = new Node("host"), c = new Node("c");
            host.Host();
            uint find = 0, token = 0, key = 0;
            World.Filter = delegate (Packet p)
            {
                if (p.FromIp != c.Ip) return true;
                if (p.Data[4] == 1) find = Get(p.Data, 5);
                if (p.Data[4] == 3) { token = Get(p.Data, 9); key = Get(p.Data, 17); }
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
                if (next == token || next == key) { Check(false, "the token follows from the search that everybody on the network sees"); return; }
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

        // ---- encryption

        private static byte[] Hex(string s)
        {
            byte[] b = new byte[s.Length / 2];
            for (int i = 0; i < s.Length; i++)
            {
                int v = s[i] <= '9' ? s[i] - '0' : s[i] - 'a' + 10;
                b[i / 2] = (byte)(b[i / 2] << 4 | v);
            }
            return b;
        }
        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
        private static bool Contains(byte[] data, byte[] part)
        {
            for (int at = 0; at + part.Length <= data.Length; at++)
            {
                int i = 0;
                while (i < part.Length && data[at + i] == part[i]) i++;
                if (i == part.Length) return true;
            }
            return false;
        }
        private static byte[] Letters(string s)
        {
            byte[] b = new byte[s.Length];
            for (int i = 0; i < s.Length; i++) b[i] = (byte)s[i];
            return b;
        }

        /// <summary>Through the same calls as the game. test_crypto.c has the library's own vectors.</summary>
        private static void CryptoVectors()
        {
            // RFC 7748, 6.1 and 5.2
            byte[] a = Hex("a546e36bf0527c9d3b16154b82465edd62144c0ac1fc5a18506a2244ba449ac4");
            byte[] b = Hex("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
            byte[] key = new byte[32], shared = new byte[32];
            NativeCrypto.PublicKey(key, b);
            Check(Same(key, Hex("de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f")), "X25519 public key");
            key = Hex("00e6db6867583030db3594c1a424b15f7c726624ec26b3353b10a903a6d0ab1c4c");
            Check(NativeCrypto.Exchange(shared, a, key, 1) == 1 && Same(shared, Hex("c3da55379de9c6908e94ea4df28d084f32eccf03491c71f754b4075577a28552")), "X25519 shared secret");
            Check(NativeCrypto.Exchange(shared, b, new byte[32], 0) == 0, "a public key of zero is refused");
            // BLAKE2b with a key of 32 bytes: made with Python's hashlib, another implementation
            byte[] k = new byte[32], m = new byte[200], h = new byte[64];
            for (int i = 0; i < 32; i++) k[i] = (byte)i;
            for (int i = 0; i < 200; i++) m[i] = (byte)(i * 3);
            NativeCrypto.Hash(h, 64, k, m, 200);
            Check(Same(h, Hex("d6bc4867c8fa5cdce53b7d96256a080be0adc124ed998e530142e2ad3fd7f9a3ea88eae3e5e754a45da3ee2da7f7ccdf0a1856d9c6454b2006fbe1732b8da72b")), "keyed BLAKE2b");
            // a packet that is sealed opens again, and each bit of it counts
            for (int size = 0; size < 200; size += 13)
            {
                byte[] p = new byte[25 + size + 16], clean = new byte[p.Length];
                for (int i = 0; i < 25 + size; i++) p[i] = (byte)(i * 5);
                Array.Copy(p, clean, 25 + size);
                NativeCrypto.Seal(p, 25, p.Length, k, 0x0102030405060708);
                byte[] wire = Altered(p, 0, 0);
                Check(NativeCrypto.Open(p, 25, p.Length, k, 0x0102030405060709) == 0 && Same(p, wire), "another number does not open it");
                Check(NativeCrypto.Open(p, 25, p.Length, a, 0x0102030405060708) == 0 && Same(p, wire), "another key does not open it");
                for (int bit = 0; bit < 8 * p.Length; bit++)
                    if (NativeCrypto.Open(Altered(wire, bit / 8, 1 << (bit % 8)), 25, p.Length, k, 0x0102030405060708) != 0) { Check(false, "bit " + T(bit) + " does not count"); return; }
                Check(NativeCrypto.Open(p, 25, p.Length, k, 0x0102030405060708) == 1, "it opens");
                for (int i = 0; i < 25 + size; i++) if (p[i] != clean[i]) { Check(false, "the text is damaged"); return; }
            }
        }

        private static byte[] Number(NetKeys k, long number) { k.Next = number; byte[] p = new byte[60]; k.Seal(p, 25); return p; }
        private static bool Takes(NetKeys k, byte[] p, long number) { return k.Open(Altered(p, 0, 0), 25, p.Length, number); }

        private static void Counters()
        {
            World.Reset(300);
            byte[] one = NetCrypto.Random(32), two = NetCrypto.Random(32);
            NetKeys a = new NetKeys(Altered(one, 0, 0), Altered(two, 0, 0)), b = new NetKeys(two, one);
            const int W = NetKeys.Window;
            byte[][] p = new byte[3 * W][];
            for (int i = 1; i < p.Length; i++) p[i] = Number(a, i);
            Check(a.Next == p.Length, "each packet has the next number");
            for (int i = W; i > 0; i--) if (!Takes(b, p[i], i)) { Check(false, "number " + T(i) + " in reverse order"); break; }
            for (int i = 1; i <= W; i++) if (Takes(b, p[i], i)) { Check(false, "number " + T(i) + " twice"); break; }
            Check(Takes(b, p[2 * W], 2 * W), "a jump");
            Check(!Takes(b, p[W], W), "just outside the window");
            Check(Takes(b, p[W + 1], W + 1) && !Takes(b, p[W + 1], W + 1), "just inside it, once");
            Check(!Takes(b, p[2 * W + 1], 2 * W + 2), "the number is part of the packet");
            Check(!Takes(b, Altered(p[2 * W + 5], 40, 1), 2 * W + 5) && Takes(b, p[2 * W + 5], 2 * W + 5), "a damaged packet does not use up its number");
            Check(!Takes(b, p[5], 5L + W * 4), "a wrong number far ahead does not move the window");
            Check(Takes(b, p[2 * W + 1], 2 * W + 1), "the window is where it was");
            Check(!Takes(b, Number(a, 0), 0) && !Takes(b, Number(a, -5), -5) && !Takes(b, Number(a, long.MinValue), long.MinValue), "numbers below one are never right");
            long last = long.MaxValue - 1;
            Check(Takes(b, Number(a, last), last) && !Takes(b, Number(a, last), last), "the last number, once");
            Check(!a.Usable, "then the key is used up");
            bool thrown = false;
            try { a.Seal(new byte[60], 25); } catch (InvalidOperationException) { thrown = true; }
            Check(thrown, "and seals nothing");
            a.Wipe();
            b.Wipe();
            Check(!a.Usable && !Takes(b, p[7], 7), "wiped keys do nothing");

            Node[] n = Lobby(2, 301);
            StartTraffic(n);
            World.Run(500);
            Link(n[1], n[0]).keys.Next = long.MaxValue - 5;
            World.Run(3000);
            Check(n[1].State == Node.Ended && n[1].Error.Length == 0, "a connection whose numbers are used up ends: " + n[1].Error);
        }

        private static void NothingReadable()
        {
            for (int room = 0; room < 2; room++)
            {
                World.Reset(310 + room);
                List<byte[]> wire = new List<byte[]>();
                World.Filter = delegate (Packet p) { wire.Add(p.Data); return true; };
                string[] name = { "ALICEhost", "BOBBYclient", "CAROLthird" };
                Node[] n = new Node[3];
                byte[] key = room == 0 ? null : NetCrypto.Random(32);
                for (int i = 0; i < 3; i++) { n[i] = new Node(name[i]); n[i].Room = key; }
                n[0].Host();
                for (int i = 1; i < 3; i++) { n[i].QuickMatch(); World.Run(3000); }
                CheckTogether(n, 3);
                n[0].StartGame();
                StartTraffic(n);
                for (int i = 0; i < 3; i++) n[i].SendReliable(5000);
                World.Run(3000);
                CheckTraffic(n);
                n[2].Leave();
                n[0].Leave();
                World.Run(500);
                List<byte[]> secrets = new List<byte[]>();
                for (int i = 0; i < 3; i++) secrets.Add(Letters(name[i].Substring(0, 5)));
                // the traffic's bodies count up in steps of 7, from any number
                for (int from = 0; from < 256; from++) { byte[] s = new byte[6]; for (int i = 0; i < 6; i++) s[i] = (byte)(from + 7 * i); secrets.Add(s); }
                secrets.Add(new byte[17]);      // unreliable bodies and padding: zeros
                if (key != null) secrets.Add(key);
                int[] types = new int[12];
                for (int i = 0; i < wire.Count; i++)
                {
                    types[wire[i][4]]++;
                    for (int s = 0; s < secrets.Count; s++)
                        if (Contains(wire[i], secrets[s])) { Check(false, "packet type " + T(wire[i][4]) + " shows secret " + T(s)); return; }
                }
                Check(Contains(wire[0], Letters("CMN3")), "the search itself works");
                Check(types[1] > 0 && types[2] > 0 && types[3] > 0 && types[4] > 0 && types[6] > 0 && types[7] > 300, "all kinds of packets were seen");
                Note(T(wire.Count) + " packets searched");
            }
        }

        private static void FreshKeys()
        {
            World.Reset(320);
            Node[] n = { new Node("a"), new Node("b") };
            List<byte[]> keys = new List<byte[]>();
            byte[] join = null;
            World.Filter = delegate (Packet p)
            {
                if (p.Data[4] != 3 && p.Data[4] != 4) return true;
                byte[] k = new byte[32];
                Array.Copy(p.Data, 17, k, 0, 32);
                if (p.Data[4] == 3) { if (join != null && Same(join, p.Data)) return true; join = p.Data; }
                keys.Add(k);
                return true;
            };
            n[0].Host();
            for (int i = 0; i < 5; i++)
            {
                n[1].QuickMatch();
                World.Run(3000);
                CheckTogether(n, 2);
                NetKeys client = Link(n[1], n[0]).keys, host = Link(n[0], n[1]).keys;
                byte[] toClient = host.sending, toHost = client.sending;
                Check(Same(toClient, client.receiving) && Same(toHost, host.receiving), "both have the same keys");
                Check(!Same(toClient, toHost), "one for each direction");
                keys.Add(Altered(toClient, 0, 0));
                n[1].Leave();
                World.Run(300);
                Check(Same(toClient, new byte[32]) && Same(toHost, new byte[32]), "wiped when the player has left");
            }
            for (int a = 0; a < keys.Count; a++) for (int b = 0; b < a; b++) if (Same(keys[a], keys[b])) { Check(false, "a key is used twice"); return; }
            Check(keys.Count == 15, T(keys.Count) + " keys seen");
        }

        /// <summary>One changed byte at every place of each kind of packet: nothing happens, and the real one still works.</summary>
        private static void AlteredBytes()
        {
            int[] changes = { 0x80, 0x01, 0xFF };
            for (int c = 0; c < changes.Length; c++)
                for (int type = 6; type <= 7; type++)
                    for (int from = 0; from < 2; from++)
                    {
                        Node[] n = Lobby(2, 330 + c);
                        Node a = n[from], b = n[1 - from];
                        a.SendReliable(30);
                        a.Stall(20000);
                        World.Run(300);
                        NetConnection l = Link(b, a);
                        PacketWriter w = Link(a, b).Begin((NetPacketType)type);
                        if (type == 7) { w.Write(Link(a, b).expected); w.Write(0u); w.Write((byte)0); w.Write(0); }
                        byte[] d = Link(a, b).Seal(w);
                        long heard = l.LastReceived;
                        int expected = l.expected;
                        for (int i = 0; i < d.Length; i++)
                        {
                            Inject(a, b, Altered(d, i, changes[c]));
                            if (i % 8 == 0) World.Step();
                        }
                        for (int length = 1; length < d.Length; length++) World.Send(a.Ip, a.Port, b.Ip, b.Port, d, length);
                        World.Run(100);
                        Check(l.LastReceived == heard && l.expected == expected && b.Players == 2 && Link(b, a) == l, "an altered packet changes nothing, type " + T(type));
                        Inject(a, b, d);
                        World.Run(100);
                        if (type == 7) Check(l.LastReceived > heard, "the real one counts");
                        else Check(b.State == Node.Ended || b.Players == 1, "the real Leave counts");
                    }

            for (int c = 0; c < changes.Length; c++)
            {
                World.Reset(340 + c);
                Node host = new Node("host"), joiner = new Node("joiner");
                host.Host();
                byte[] join = null, accept = null;
                World.Filter = delegate (Packet p)
                {
                    if (p.Data[4] == 3 && p.FromPort != 1) { join = p.Data; return false; }
                    if (p.Data[4] == 4) { accept = p.Data; return false; }
                    return true;
                };
                joiner.QuickMatch();
                World.RunUntil(delegate { return join != null; }, 5000);
                byte[] first = join;
                for (int i = 0; i < NetHandshake.JoinSize; i++)
                {
                    byte[] d = Altered(first, i, changes[c]);
                    World.Send(joiner.Ip, 1, host.Ip, host.Port, d, d.Length);
                    if (i % 8 == 0) World.Step();
                }
                World.Run(100);
                Check(host.Players == 1 && host.Session.joins == 0 && accept == null, "an altered Join costs no key exchange");
                World.Filter = delegate (Packet p) { if (p.Data[4] == 4) { accept = p.Data; return false; } return true; };
                World.RunUntil(delegate { return accept != null; }, 1000);
                Check(host.Players == 2, "the real one counts");
                first = accept;
                for (int i = 0; i < first.Length; i++)
                {
                    if (i == 4 && changes[c] == 1) continue;      // makes it a Refuse: see crypto_forged_refusal
                    Packet p = new Packet();                      // not through the filter
                    p.FromIp = host.Ip;
                    p.FromPort = host.Port;
                    p.ToIp = joiner.Ip;
                    p.ToPort = joiner.Port;
                    p.Data = Altered(first, i, changes[c]);
                    World.Flying.Add(p);
                    if (i % 8 == 0) World.Step();
                }
                World.Run(100);
                Check(joiner.State == Node.Joining, "an altered Accept changes nothing");
                World.Filter = null;
                World.Run(600);
                Check(joiner.State == Node.Client, "the real one counts");
                CheckTogether(new Node[] { host, joiner }, 2);
            }
        }

        private static void Replay()
        {
            Node[] n = Lobby(3, 350);
            List<byte[]> sent = new List<byte[]>();
            World.Filter = delegate (Packet p) { if (p.FromIp == n[1].Ip && p.ToIp == n[0].Ip) sent.Add(p.Data); return true; };
            StartTraffic(n);
            World.Run(3000);
            World.Filter = null;
            for (int i = 0; i < sent.Count; i += 2) Inject(n[1], n[0], sent[i]);
            World.Run(500);
            CheckTraffic(n);
            n[1].Crash();
            World.Run(200);
            long heard = Link(n[0], n[1]).LastReceived;
            for (int k = 0; k < 310; k++)
            {
                for (int i = 0; i < 20; i++) Inject(n[1], n[0], sent[(k * 20 + i) % sent.Count]);
                World.Run(100);
                if (k < 250 && Link(n[0], n[1]).LastReceived != heard) { Check(false, "a copy counts as a sign of life"); return; }
            }
            Check(n[0].Players == 2 && n[2].Players == 2, "copies do not keep a dead player in the session");

            // an earlier visit's packets, among them its Leave and its Join, in a later visit
            sent.Clear();
            Node c = new Node("c");
            World.Filter = delegate (Packet p) { if (p.FromIp == c.Ip && p.ToIp == n[0].Ip) sent.Add(p.Data); return true; };
            c.QuickMatch();
            World.Run(3000);
            c.Leave();
            World.Run(300);
            c.QuickMatch();
            World.Run(3000);
            World.Filter = null;
            int[] types = new int[12];
            for (int i = 0; i < sent.Count; i++) { types[sent[i][4]]++; Inject(c, n[0], sent[i]); }
            Check(types[3] >= 2 && types[6] == 3 && types[7] > 0, "a Join, a Leave and Data were recorded");
            World.Run(500);
            Check(c.State == Node.Client && c.Players == 3 && n[0].Players == 3, "an earlier Leave does not end a later visit");
            c.Leave();
            World.Run(300);
            // a stranger makes the host forget the Joins that were taken back, then repeats the old ones
            for (int i = 0; i < 100; i++) Inject(c, n[0], Joining(n[0], JoinText(1, 0, "x")).Cancel());
            for (int i = 0; i < sent.Count; i++) Inject(c, n[0], sent[i]);
            World.Run(500);
            Check(n[0].Players == 2, "nor does an old Join bring a player back: " + Roster(n[0]));
        }

        private static void WrongPlace()
        {
            Node[] n = Lobby(3, 360);
            List<Packet> sent = new List<Packet>();
            World.Filter = delegate (Packet p) { if (p.Data[4] == 7) sent.Add(p); return true; };
            StartTraffic(n);
            World.Run(1000);
            for (int i = 0; i < 3; i++) n[i].Traffic = false;
            World.Run(1000);
            World.Filter = null;
            n[1].Stall(5000);
            n[2].Stall(5000);
            World.Run(100);
            NetConnection l1 = Link(n[0], n[1]), l2 = Link(n[0], n[2]);
            long heard1 = l1.LastReceived, heard2 = l2.LastReceived;
            for (int i = 0; i < sent.Count; i++)
            {
                byte[] d = Altered(sent[i].Data, 0, 0);
                if (sent[i].FromIp == n[0].Ip)
                    World.Send(sent[i].ToIp, sent[i].ToPort, n[0].Ip, n[0].Port, d, d.Length);      // back to its sender
                else
                {
                    Node other = sent[i].FromIp == n[1].Ip ? n[2] : n[1];      // as if another player had sent it
                    NetConnection l = other == n[1] ? l1 : l2;
                    Inject(other, n[0], d);
                    d = Altered(d, 0, 0);
                    for (int k = 0; k < 8; k++) d[9 + k] = (byte)(l.Token >> (8 * k));
                    Inject(other, n[0], d);
                    d = Altered(d, 0, 0);
                    Put(d, 17, (uint)(50000 + i));
                    Inject(other, n[0], d);
                }
                if (i % 10 == 0) World.Step();
            }
            World.Run(100);
            Check(sent.Count > 100 && l1.LastReceived == heard1 && l2.LastReceived == heard2, "no packet counts in another direction or from another player");
            World.Run(6000);
            CheckTogether(n, 3);

            // the same machines in a later session
            for (int i = 0; i < 3; i++) n[i].Leave();
            World.Run(500);
            for (int i = 0; i < 3; i++) n[i].Restart();
            n[0].Host();
            n[1].QuickMatch();
            World.Run(3000);
            n[2].QuickMatch();
            World.Run(3000);
            CheckTogether(n, 3);
            for (int i = 0; i < sent.Count; i++)
            {
                byte[] d = Altered(sent[i].Data, 0, 0);
                World.Send(sent[i].FromIp, sent[i].FromPort, sent[i].ToIp, sent[i].ToPort, d, d.Length);
                d = Altered(d, 0, 0);
                Put(d, 5, n[0].Session.hosting.Session);
                World.Send(sent[i].FromIp, sent[i].FromPort, sent[i].ToIp, sent[i].ToPort, d, d.Length);
                if (i % 10 == 0) World.Step();
            }
            StartTraffic(n);
            World.Run(1000);
            CheckTraffic(n);
            CheckTogether(n, 3);
        }

        private static void ForgedAddress()
        {
            // a Join that claims to come from a player who is in the session, also while that player is loading
            Node[] n = Lobby(3, 370);
            World.Run(2000);
            n[1].Stall(5000);
            for (int i = 0; i < 80; i++)
            {
                Inject(n[1], n[0], Joining(n[0], JoinText(1, 0, "x")).Join);
                World.Run(50);
                if (i == 30) CheckTogether(new Node[] { n[0], n[2] }, 3);
            }
            Check(n[1].State == Node.Client && Link(n[0], n[1]) != null, "the player stays");
            World.Run(12000);      // an open game lets strangers in, also under this address; they are never heard
            CheckTogether(n, 3);
            StartTraffic(n);
            World.Run(500);
            CheckTraffic(n);

            // "I do not know this session", from anybody who has seen the token; and asking others for the proof
            Watch(n[1]);
            World.Run(1000);
            byte[] real = lastData;
            List<byte[]> gone = new List<byte[]>();
            Node other = new Node("other");
            other.Host();
            Array.Copy(n[0].InstallKey, other.InstallKey, 32);      // a second program on the host's PC
            other.Port = 3175;
            World.Filter = delegate (Packet p) { if (p.Data[4] == 9) gone.Add(p.Data); return true; };
            Inject(n[1], other, real);                              // the attacker writes the player's address on it
            Inject(new Node("enemy"), n[0], real);
            Inject(n[1], n[0], Altered(real, 5, 1));
            World.Run(100);
            World.Filter = null;
            Check(gone.Count == 2, T(gone.Count) + " answers");
            for (int i = 0; i < gone.Count; i++)
            {
                byte[] d = Altered(gone[i], 0, 0);
                Array.Copy(real, 5, d, 5, 12);
                Inject(n[0], n[1], d);
                Inject(n[1], n[0], d);
            }
            byte[] zero = new byte[33];
            Array.Copy(real, zero, 17);
            zero[4] = 9;
            Inject(n[0], n[1], zero);
            Inject(n[1], n[0], zero);
            World.Run(500);
            CheckTogether(new Node[] { n[0], n[1], n[2] }, 3);
        }

        private static void CopiedJoin()
        {
            for (int how = 0; how < 4; how++)
            {
                // a player restarts (how 0, 1) or is new (2, 3), and somebody who hears everything sends copies of
                // his packets from his own address: the Join only, or everything, before the real ones arrive
                World.Reset(420 + how);
                Node host = new Node("host"), b = new Node("b"), c = new Node("c");
                host.Room = b.Room = c.Room = NetCrypto.Random(32);
                host.Host();
                b.QuickMatch();
                World.Run(3000);
                if (how < 2)
                {
                    c.QuickMatch();
                    World.Run(3000);
                    c.Crash();
                    World.Run(1000);
                    c.Restart();
                }
                int copies = 0;
                World.Filter = delegate (Packet p)
                {
                    if (p.FromIp != c.Ip || p.ToIp != host.Ip || (p.Data[4] != 3 && (how % 2 == 0 || p.Data[4] != 7))) return true;
                    if (p.Data[4] == 7 && ++copies > 12) return true;
                    Packet copy = new Packet();
                    copy.FromIp = 0x0A0000FE;
                    copy.FromPort = 5555;
                    copy.ToIp = p.ToIp;
                    copy.ToPort = p.ToPort;
                    copy.Data = p.Data;
                    World.Flying.Add(copy);
                    return p.Data[4] != 3 || World.Random.Next(3) == 0;      // and most of the real Joins are lost
                };
                c.QuickMatch();
                World.Run(9000);
                Check(c.State == Node.Client, "the player gets in, " + T(how) + ", state " + T(c.State));
                CheckTogether(new Node[] { host, b, c }, 3);
                Node[] all = { host, b, c };
                for (int i = 0; i < 3; i++) all[i].From.Clear();
                for (int i = 0; i < 3; i++) all[i].SentReliable = all[i].SentUnreliable = 0;
                if (c.State != Node.Client) return;
                StartTraffic(all);
                World.Run(2000);
                CheckTraffic(all);
                Check(Link(host, c) != null, "the host sends to the real address");
            }

            // copies of everything arrive first for a while, at the start or later; then they stop
            for (int late = 0; late < 2; late++)
                for (int most = 10; most <= 70; most += 30)
                {
                    World.Reset(424);
                    Node a = new Node("a"), c = new Node("c");
                    a.Host();
                    c.QuickMatch();
                    int copies = 0;
                    a.Traffic = c.Traffic = most == 70;      // in a quiet lobby that many take longer than the time limit of 30 s
                    if (late == 1) { World.Run(8000); Check(c.State == Node.Client, "joined"); }
                    World.Filter = delegate (Packet p)
                    {
                        if (p.FromIp != c.Ip || p.Data[4] != 7 || ++copies > most) return true;
                        World.Send(0x0A0000FE, 5555, p.ToIp, p.ToPort, p.Data, p.Data.Length);
                        return true;
                    };
                    World.Run(60000);
                    Check(copies > most && c.State == Node.Client && a.Players == 2 && Link(a, c) != null, T(most) + " copies that came first do not cost the player his place");
                }

            // a Join that the host never got, sent as a player of the room who is playing
            World.Reset(430);
            Node h = new Node("h"), victim = new Node("victim"), d = new Node("d");
            h.Room = victim.Room = d.Room = NetCrypto.Random(32);
            h.Host();
            victim.QuickMatch();
            World.Run(3000);
            byte[] join = null;
            World.Filter = delegate (Packet p) { if (p.Data[4] == 3) { join = p.Data; return false; } return true; };
            d.QuickMatch();
            World.RunUntil(delegate { return join != null; }, 5000);
            for (int i = 0; i < 60; i++) { World.Filter = null; Inject(victim, h, join); World.Filter = delegate (Packet p) { return p.Data[4] != 3; }; World.Run(50); }
            Check(victim.State == Node.Client && victim.Error.Length == 0, "the player stays");
            World.Run(15000);
            CheckTogether(new Node[] { h, victim }, 2);
        }

        private static void FlushedCancels()
        {
            World.Reset(440);
            Node host = new Node("host"), c = new Node("c");
            host.Room = c.Room = NetCrypto.Random(32);
            byte[] join = null;
            host.Host();
            World.Filter = delegate (Packet p) { if (p.Data[4] == 3) { join = p.Data; return false; } return true; };
            c.QuickMatch();
            World.RunUntil(delegate { return c.State == Node.Failed; }, 12000);
            World.Run(100);
            World.Filter = null;
            NetHosting h = host.Session.hosting;
            for (int i = 0; i < 100; i++)
            {
                NetJoining j = NetJoining.Create(h.Session, h.SessionKey, NetCrypto.NoKey);
                Inject(c, host, j.Cancel());
            }
            Inject(c, host, join);
            World.Run(500);
            Check(c.State == Node.Failed && host.Players == 1 && host.Session.joins == 0, "a Join that was taken back stays so");
        }

        private static void DroppedMemory()
        {
            Node[] n = Lobby(2, 450);
            long before = GC.GetTotalMemory(true);
            for (int round = 0; round < 5; round++)
            {
                Node bad = new Node("bad");
                bad.QuickMatch();
                World.Run(3000);
                bool sending = false;
                World.Filter = delegate (Packet p)
                {
                    if (p.FromIp != bad.Ip || p.Data[4] != 7 || sending) return true;
                    sending = true;
                    if (Link(bad, n[0]) != null) Inject(bad, n[0], Genuine(bad, n[0], new byte[13]));
                    sending = false;
                    return false;
                };
                for (int i = 0; i < 60 && n[0].Players == 3; i++) { n[1].SendReliable(200000); World.Run(300); }
                Check(n[0].Players == 2, "dropped");
                World.Filter = null;
                bad.Crash();
                World.Run(1000);
            }
            long used = GC.GetTotalMemory(true) - before;
            Check(used < 12000000, "the memory in use grew by " + T(used / 1000000) + " MB after 5 dropped players");
        }

        private static void ForgedRefusal()
        {
            World.Reset(380);
            Node host = new Node("host"), c = new Node("c");
            host.Host();
            World.Filter = delegate (Packet p)
            {
                if (p.Data[4] != 3 || p.FromIp != c.Ip) return true;
                NetPacket join = new NetPacket();
                join.Data = p.Data;
                byte[] no = new byte[33];
                Array.Copy(p.Data, no, 17);
                no[4] = 5;
                Array.Copy(NetHosting.Create(NetCrypto.NoKey).Refusal(join), 0, no, 17, 16);
                World.Send(host.Ip, host.Port, c.Ip, c.Port, no, 33);
                return true;
            };
            c.QuickMatch();
            World.Run(4000);
            Check(c.State == Node.Client && host.Players == 2, "a forged Refuse does not keep a player out");

            // in a room nobody can forge it, also while the host is silent
            World.Reset(381);
            host = new Node("host");
            c = new Node("c");
            host.Room = c.Room = NetCrypto.Random(32);
            byte[] real = null;
            host.Host();
            c.QuickMatch();
            World.RunUntil(delegate { return c.State == Node.Joining; }, 5000);
            host.Stall(2000);
            World.Filter = delegate (Packet p)
            {
                if (p.Data[4] != 3 || real != null) return true;
                real = p.Data;
                NetPacket join = new NetPacket();
                join.Data = p.Data;
                byte[] no = new byte[33];
                Array.Copy(p.Data, no, 17);
                no[4] = 5;
                Array.Copy(NetHosting.Create(NetCrypto.NoKey).Refusal(join), 0, no, 17, 16);
                World.Send(host.Ip, host.Port, c.Ip, c.Port, no, 33);
                return true;
            };
            World.Run(4000);
            Check(real != null && c.State == Node.Client, "a Refuse from a stranger to the room does nothing");
        }

        private static void RoomKey()
        {
            World.Reset(390);
            byte[] key = NetCrypto.Random(32);
            Node a = new Node("a"), b = new Node("b"), open = new Node("open"), wrong = new Node("wrong");
            a.Room = b.Room = key;
            wrong.Room = Altered(key, 31, 1);
            a.Host();
            b.QuickMatch();
            World.Run(50);
            open.QuickMatch();
            World.Run(4000);
            wrong.QuickMatch();
            World.Run(6000);
            CheckTogether(new Node[] { a, b }, 2);
            Check(b.State == Node.Client, "who has the key joins");
            Check(open.State == Node.Hosting && open.Players == 1, "an open search does not find the room");
            Check(wrong.State == Node.Hosting && wrong.Players == 1, "nor does a search with another key find anything");
            Node late = new Node("late");
            late.QuickMatch();
            World.Run(4000);
            Check(open.Players == 2 && late.State == Node.Client, "open games go on as before beside it");
            StartTraffic(new Node[] { a, b });
            World.Run(1000);
            CheckTraffic(new Node[] { a, b });

            // a private game (no public slots) is found by who has the key
            World.Reset(391);
            a = new Node("a");
            b = new Node("b");
            open = new Node("open");
            a.Room = b.Room = key;
            a.Host();
            a.Session.PrivateGamerSlots = 4;
            b.QuickMatch();
            open.QuickMatch();
            World.Run(9000);
            Check(a.Players == 2 && b.State == Node.Client && open.Players == 1, "a private game takes invited players only");

            // two who search at once with the same key
            World.Reset(392);
            a = new Node("a");
            b = new Node("b");
            a.Room = b.Room = key;
            a.QuickMatch();
            b.QuickMatch();
            World.Run(12000);
            CheckTogether(new Node[] { a, b }, 2);
        }

        private static void WrongRoomKey()
        {
            byte[] key = null;
            long[] took = new long[4];
            for (int how = 0; how < 4; how++)
            {
                World.Reset(400);
                if (key == null) key = NetCrypto.Random(32);
                Node a = new Node("a"), c = new Node("c");
                a.Room = c.Room = key;
                a.Host();
                c.QuickMatch();
                Check(World.RunUntil(delegate { return c.State == Node.Probing; }, 5000), "found");
                // it knows the session and its public key, but not the room key
                if (how == 0) c.available[0].Room = Altered(key, 0, 1);
                if (how == 1) c.available[0].Room = NetCrypto.NoKey;
                if (how == 2) a.Session.StartGame();      // the right key, but the session takes nobody in
                List<byte[]> seen = new List<byte[]>();
                World.RunUntil(delegate { return c.State == Node.Joining; }, 5000);
                World.Filter = delegate (Packet p) { if (p.FromIp == a.Ip) seen.Add(p.Data); return true; };
                long from = World.Now;
                World.RunUntil(delegate { return c.State != Node.Joining; }, 8000);
                took[how] = (World.Now - from) / World.Ms;
                if (how == 3) { Check(c.State == Node.Client, "the right key joins"); continue; }
                Check(c.State == Node.Failed && a.Players == 1 && a.Joined == 1, "refused, and no slot was reserved");
                Check(a.Session.joins == 0, "and no key exchange was done");
                Check(seen.Count > 0, "there is an answer");
                for (int i = 0; i < seen.Count; i++) Check(seen[i][4] == 5 && seen[i].Length == 33, "the same answer in every case");
            }
            // who has the key knows that the answer is genuine, the others wait for a better one
            Check(took[2] < 1000 && took[0] < 6500 && took[0] == took[1], "took " + T(took[0]) + ", " + T(took[1]) + ", " + T(took[2]) + " ms");
        }

        private static void NoRandomNumbers()
        {
            World.Reset(410);
            Node a = new Node("a");
            Native.Node = a;
            World.NoRandom = true;
            List<SignedInGamer> me = new List<SignedInGamer>();
            me.Add(new SignedInGamer("a", PlayerIndex.One));
            int lines = Native.LogLines;
            bool thrown = false;
            try { NetworkSession.EndCreate(NetworkSession.BeginCreate(NetworkSessionType.PlayerMatch, me, 4, 0, Node.Properties(), null, null)); }
            catch (NetworkNotAvailableException) { thrown = true; }
            Check(thrown && Native.LogLines > lines, "no session is created, with a line in the log");
            thrown = false;
            try { NetworkSession.EndFind(NetworkSession.BeginFind(NetworkSessionType.PlayerMatch, me, Node.Properties(), null, null)); }
            catch (NetworkNotAvailableException) { thrown = true; }
            Check(thrown && World.PacketsSent == 0, "no search");
            Native.Node = null;

            World.Reset(411);
            Node host = new Node("host"), c = new Node("c");
            host.Host();
            c.QuickMatch();
            World.RunUntil(delegate { return c.State == Node.Probing; }, 5000);
            World.NoRandom = true;
            lines = Native.LogLines;
            World.Run(3000);
            Check(c.State == Node.Failed && host.Players == 1 && Native.LogLines > lines, "no joining");

            World.Reset(412);
            host = new Node("host");
            c = new Node("c");
            host.Host();
            c.QuickMatch();
            World.Filter = delegate (Packet p) { if (p.Data[4] == 3) World.NoRandom = true; return true; };
            World.Run(5000);
            Check(c.State == Node.Failed && host.Players == 1 && host.InSession, "a host without random numbers takes nobody in and goes on");
        }
    }
}
