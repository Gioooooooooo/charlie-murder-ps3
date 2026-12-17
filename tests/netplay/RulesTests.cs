// Tests of NetRules, the checker of the game's messages. Every message here is written by the Say class,
// field by field as the game writes it, with invented contents. First the checker alone, then whole
// sessions of machines that talk like the game.
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework.GamerServices;
using Microsoft.Xna.Framework.Net;

namespace Microsoft.Xna.Framework
{
    /// <summary>Writes a packet of game messages.</summary>
    internal sealed class Say
    {
        private readonly PacketWriter w = new PacketWriter();
        internal Say() { w.Write((byte)0); }
        internal Say B(params int[] bytes) { for (int i = 0; i < bytes.Length; i++) w.Write((byte)bytes[i]); return this; }
        internal Say S(params int[] shorts) { for (int i = 0; i < shorts.Length; i++) w.Write((short)shorts[i]); return this; }
        internal Say I(params int[] ints) { for (int i = 0; i < ints.Length; i++) w.Write(ints[i]); return this; }
        internal Say F(params float[] floats) { for (int i = 0; i < floats.Length; i++) w.Write(floats[i]); return this; }
        internal Say T(string s) { w.Write(s); return this; }
        internal Say Raw(byte[] d) { w.Write(d); return this; }
        internal byte[] Open() { return w.ToArray(); }             // without an end
        internal byte[] End() { w.Write((byte)1); return w.ToArray(); }
        /// <summary>The messages without the state in front.</summary>
        internal byte[] Body() { byte[] d = w.ToArray(), r = new byte[d.Length - 1]; Array.Copy(d, 1, r, 0, r.Length); return r; }

        internal Say PlayerUpdate(int character, int band = 0) { return B(0, 3, character, band); }
        /// <summary>Message 3. The bits of b and c say which of the optional fields are there.</summary>
        internal Say Character(int animation, byte[] tail, int b = 0, int c = 0x40) { return B(3).CharacterFields(animation, tail, b, c); }
        internal Say CharacterFields(int animation, byte[] tail, int b, int c, int weapon = 12, int other = 9, int job = 3)
        {
            S(640, 700, 0, 10, 0, 0).F(250f).B(0x05, b, c);
            if ((c & 128) != 0) B(12);
            if ((b & 1) != 0) B(other);
            if ((b & 2) != 0) B(other);
            if ((c & 4) != 0) S(weapon).B(255, 10, 30);
            if ((c & 8) != 0) S(weapon).B(255, 10);
            if ((c & 16) != 0) B(2, 5);
            if ((c & 32) != 0) B(20);
            if ((b & 4) != 0)
            {
                B(1, job, 255).S(100, 200);
                if (job == 29) S(5, 6).F(1.5f);
            }
            B(animation, 1, 10);
            if ((b & 4) != 0) return this;
            B(0);
            if ((b & 8) != 0) B(other).S(1, 2, 3).B(4);
            if ((b & 16) != 0) B(2, 4);
            if ((b & 64) != 0) B(9);
            return tail == null ? this : Raw(tail);
        }
        internal Say Trigger(int character, int weapon = -2, int what = -1)
        {
            S(650, 700, 40).B(10, 1).S(345).B(character, what >= 0 ? what : weapon > -2 ? 1 : 0);
            return weapon > -2 ? S(weapon).B(0, 255, 20) : this;
        }
        internal Say Clothes(int kind, int layers)
        {
            B(kind, 4, layers);
            for (int i = 0; i < layers; i++) B(50, 40, 30, 50);
            T("Some Hat").S(1, 2, 3, 4).B(5, 1);
            for (int i = 0; i < 4; i++) B(0).S(0);
            return F(12.5f);
        }
        internal Say Stats(int level, int skill = 3, int spell = -1)
        {
            return B(5).S(skill, 1, 2, 3, 0, 0).B(0x11, 0, spell, 255, 255, 0, 255, 255, 255, 255, 255, 255, 255, 8).S(level);
        }
        internal Say Place() { return S(10, 20, 30, 0, 0, 500); }
        internal Say Relic(int n) { return Place().B(3).I(n); }
        internal Say Item(int def) { return Place().B(4).I(def, 2); }
        internal Say Food() { return Place().B(2).T("Taco").I(1, 2, 3, 0, 0, 0, 0, 0).T("A taco.").I(50, 0).F(2f).I(0); }
        internal Say LootClothes(int layers)
        {
            Place().B(1).I(1).B(0).I(layers);
            for (int i = 0; i < layers; i++) T("hat_layer").F(1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0);
            return T("Some Hat").I(3, 0).T("Some Hat").I(1, 2, 3, 4, 3, 1, 0, 0, 2, 5, 0, 0, 0, 0).F(9.5f);
        }
        internal Say Object(int def, int carried = -1) { return def < 0 ? B(0) : B(1).S(1, 2, 3, def, carried, 0, 0, 0); }
        /// <summary>Message 47: whose each character is.</summary>
        internal Say Map(params int[] gamers)
        {
            B(47);
            for (int i = 0; i < 4; i++) if (i < gamers.Length && gamers[i] > 0) B(1, gamers[i], 3, 0, 0); else B(0);
            return this;
        }
        internal Say Enemies(int n, int first = 4)
        {
            B(12, n);
            for (int i = 0; i < n; i++)
            {
                B(first + i).S(40 + i);
                if (i == 0) B(0x35, 3, 20).S(1, 2).B(7, 5).S(0, 0);      // two effects
                else B(0x07);
                CharacterFields(5, null, 4 | (i == 1 ? 1 : 0), i == 2 ? 4 : 0x40, 12, 0, i == 3 ? 29 : 3);
            }
            return this;
        }
        internal Say Mode(int mode)
        {
            B(10, mode);
            HostFields(mode);
            return B(7);
        }
        private Say Seats(bool on = true) { return on ? B(1).F(1f, float.NaN, 0f, 0.5f) : B(0); }
        private Say Base() { return B(2).F(1.5f); }
        private void Aims() { B(1, 0).S(5, 6).B(1).B(0).B(1, 2).S(5, 6).B(0).B(0); }
        private void HostFields(int mode)
        {
            switch (mode)
            {
                case 255: break;
                case 0: Base().F(1, 2).B(1).Seats(); break;
                case 6: Base().F(1, 2).B(1, 1).F(3, 4).B(0).Seats(false).B(1); break;
                case 7: Base().F(1, 2).B(1).F(3).Seats(); break;
                case 8: Base().Seats().B(1, 2, 0, 0); break;
                case 10: B(1, 255); break;
                case 11: Base().B(1, 2, 1).S(4, 100, 200).B(20).S(300, 100, 200).B(21).S(-1).Seats(); break;
                case 13: Base().F(1, 2).B(1).Seats(false).B(0); break;
                case 14: case 87: S(1, 2).B(3).Base(); break;
                case 15: case 16: case 49: B(1).Base(); break;
                case 25: Aims(); B(5, 1, 2).S(300).B(9, 1, 2).S(300).B(255).Base(); break;
                case 26: S(1, 2, 3, 4).F(1, 2).Base(); break;
                case 27: B(1, 2, 3, 4, 5, 6, 7, 8).Base(); break;
                case 43: B(3); break;
                case 50: Base().Seats(); break;
                case 59: S(1, 2, 3, 4, 5, 6, 7, 8).F(1).S(1, 2, 3, 4).F(1, 2).Base(); break;
                case 64: B(1).S(1, 2, 3, 4).F(1, 2).Base(); break;
                case 72: Seats().Base(); break;
                default: Base(); break;
            }
        }
        internal Say ClientMode(int mode)
        {
            B(11, mode);
            switch (mode)
            {
                case 0: case 6: case 7: case 11: case 13: case 50: case 72: return Seats();
                case 8: return Seats(false).B(1, 2, 3, 4);
                case 25: Aims(); return this;
                case 27: return B(1, 2, 3, 4, 5, 6, 7, 8);
                case 62: return B(0, 1, 1, 0, 1, 0, 0);
                case 63: return B(0, 0, 1, 1, 0, 0);
            }
            return this;
        }
        /// <summary>Message 14; the game writes a 255 after it.</summary>
        internal Say OpenMap(string level, string left, int objects, int def = 5)
        {
            B(14).T(level).T(left).B(1, 3);
            for (int i = 0; i < 128; i++) if (i < objects) S(def, 1, 2, 3); else S(-1);
            return this;
        }
        internal Say Script(params string[] flags)
        {
            B(26, flags.Length);
            for (int i = 0; i < flags.Length; i++) T(flags[i]);
            return B(12, 30, 10, 2, 4, 5);
        }
        internal Say Flags(params string[] flags)
        {
            B(40);
            for (int i = 0; i < flags.Length; i++) T(flags[i]);
            return T("");
        }
    }

    internal static class RulesTests
    {
        private const string Game = "game/";
        private static void Check(bool ok, string what) { Tests.Check(ok, what); }
        private static string T(int n) { return n.ToString(); }

        internal static void AddTo(Action<string, Action> add)
        {
            add("rules_honest_messages", Honest);
            add("rules_wrong_sender", WrongSender);
            add("rules_dishonest_fields", Dishonest);
            add("rules_batches", Batches);
            add("rules_cut_off_packets", CutOff);
            add("rules_random_packets", RandomPackets);
            add("rules_animations_with_extra_bytes", Animations);
            add("rules_clothes_layers", ClothesLayers);
            add("rules_own_character_only", OwnCharacter);
            add("rules_flags", Flags);
            add("rules_level_names", LevelNames);
            add("rules_former_host", FormerHost);
            add("rules_rates", Rates);
            add("rules_score", Score);
            add("rules_watch_only", WatchOnly);
            add("rules_own_messages", OwnMessages);
            add("rules_bans", Bans);
            add("session_honest_play", HonestPlay);
            add("session_honest_play_bad_network", HonestPlayBadNetwork);
            add("session_cheater_is_removed_and_banned", CheaterRemoved);
            add("session_watch_only_removes_nobody", OnlyWatching);
            add("session_ban_hits_nobody_else", BanHitsNobodyElse);
            add("session_rare_cheating_is_only_dropped", RareCheating);
            add("session_nothing_bad_is_passed_on", NotPassedOn);
            add("session_client_leaves_bad_host", BadHost);
            add("session_pretending_to_be_another", Pretending);
            add("session_places_of_machines_that_do_not_play", Places);
        }

        // ---- the checker alone

        private static NetRules rules;
        private static NetworkGamer hostGamer, a, b;
        private static long now;

        /// <summary>A session with the host and the players a and b. Their characters are 0, 1 and 2, and they know it.</summary>
        private static void Start(bool atHost = true, bool known = true, string folder = "none/")
        {
            NetRules.Enabled = true;
            NetRules.WatchOnly = false;
            NetRules.Folder = folder;
            Native.Kept = new List<string>();
            now = 1000 * NetTransport.Second;
            rules = new NetRules(atHost);
            hostGamer = new NetworkGamer("host", 1, new NetworkMachine(1));
            a = new NetworkGamer("a", 2, new NetworkMachine(2));
            b = new NetworkGamer("b", 3, new NetworkMachine(3));
            rules.NewMachine(2, now);
            rules.NewMachine(3, now);
            if (known)
            {
                byte[] map = new Say().Map(1, 2, 3).End();
                if (atHost) rules.Sent(hostGamer, false, map, now); else rules.Check(hostGamer, false, map, now);
                byte[] first = OnMap(1), second = OnMap(2);
                Check(rules.Check(a, atHost, first, now) == first && rules.Check(b, atHost, second, now) == second, "the first packets: " + LastLine());
            }
            Native.Kept.Clear();
        }
        private static byte[] OnMap(int character) { return new Say().B(22, character).S(1, 2).B(10, 0).S(3, -1).End(); }
        private static byte[] Give(NetworkGamer from, byte[] packet, bool toHost = true) { return rules.Check(from, toHost, packet, now); }
        private static bool Logged(string what)
        {
            for (int i = 0; i < Native.Kept.Count; i++) if (Native.Kept[i].IndexOf(what) >= 0) return true;
            return false;
        }
        private static string LastLine() { return Native.Kept.Count == 0 ? "nothing was logged" : Native.Kept[Native.Kept.Count - 1]; }
        private static bool Equal(byte[] x, byte[] y)
        {
            if (x == null || y == null || x.Length != y.Length) return false;
            for (int i = 0; i < x.Length; i++) if (x[i] != y[i]) return false;
            return true;
        }

        private sealed class Example
        {
            internal string Name;
            internal int Kind;
            internal char Who;       // h: the host sends it, t: a client to the host, x: anyone to anyone
            internal byte[] Body;
        }
        private static void Put(List<Example> l, char who, string name, Say s)
        {
            Example e = new Example();
            e.Name = name;
            e.Who = who;
            e.Body = s.Body();
            e.Kind = e.Body[0];
            l.Add(e);
        }

        private static List<Example> Examples()
        {
            List<Example> l = new List<Example>();
            Put(l, 'x', "player", new Say().PlayerUpdate(4, 3));
            Put(l, 'x', "player at the start", new Say().B(0, 0, 0, 0));
            Put(l, 'x', "clothes", new Say().B(2, 15, 3).Clothes(163, 6).B(255).Clothes(0, 1).B(255));
            Put(l, 'x', "no clothes", new Say().B(2, 0, 0, 255, 255, 255, 255));
            Put(l, 'x', "character", new Say().Character(3, null));
            Put(l, 'x', "character with everything", new Say().Character(30, null, 1 | 2 | 8 | 16 | 32 | 64 | 128, 255));
            Put(l, 'x', "character with a body part", new Say().B(3).CharacterFields(8, null, 0, 0x4C, 2048 + 31, 0));
            Put(l, 'x', "character with a barrel", new Say().B(3).CharacterFields(8, null, 0, 0x44, 2176 + 127, 0));
            Put(l, 'x', "character with the last weapon", new Say().B(3).CharacterFields(8, null, 0, 0x44, 84, 0));
            Put(l, 'h', "test menu", new Say().B(4, 12));
            Put(l, 'x', "stats", new Say().Stats(1));
            Put(l, 'x', "stats at the top level", new Say().Stats(50, 60, 7));
            Put(l, 'x', "status", new Say().B(6, 0));
            Put(l, 'x', "status with the inventory", new Say().B(6, 1, 3, 4));
            Put(l, 'x', "status with the phone", new Say().B(6, 2, 12).I(5000).B(3));
            Put(l, 'x', "status with the camera", new Say().B(6, 0xE0 | 4));
            Put(l, 'x', "relics", new Say().B(7, 1, 0, 0x80, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xF8).B(4, 5, 6));
            Put(l, 'h', "mode begins", new Say().B(9, 90));
            for (int m = 0; m < 91; m++) Put(l, 'h', "mode " + T(m) + " of the host", new Say().Mode(m));
            Put(l, 'h', "no mode", new Say().Mode(255));
            for (int m = 0; m < 91; m++) Put(l, 't', "mode " + T(m) + " of a client", new Say().ClientMode(m));
            Put(l, 'h', "enemies", new Say().Enemies(12));
            Put(l, 'h', "no enemies", new Say().Enemies(0));
            Put(l, 'h', "leaving", new Say().B(13, 3).T("street2").B(40));
            Put(l, 'h', "leaving for the map", new Say().B(13, 5).T("*exittoworldmap*").B(0));
            Put(l, 'h', "next level", new Say().OpenMap("street2", "", 128, 76));
            Put(l, 'h', "items", new Say().B(15, 4, 0).LootClothes(6).B(5).Food().B(62).Relic(99).B(63).Item(21));
            Put(l, 't', "picks up", new Say().B(16, 63));
            Put(l, 'h', "gets", new Say().B(17, 3).Relic(0).B(17, 3).Item(0));
            Put(l, 't', "drops", new Say().B(18).LootClothes(2));
            Put(l, 't', "drops nothing", new Say().B(18).Place().B(0));
            Put(l, 't', "a door", new Say().B(19).T("castleshops"));
            Put(l, 'x', "to the map", new Say().B(20, 1));
            Put(l, 'h', "to a level", new Say().B(21).T("hell"));
            Put(l, 'x', "revives", new Say().B(23, 3));
            Put(l, 't', "teams up", new Say().B(24, 0));
            Put(l, 'h', "a team", new Say().B(25, 0, 3));
            Put(l, 'h', "script", new Say().Script("door1", "boss dead!", ""));
            Put(l, 'h', "script without news", new Say().B(26, 0, 12, 0, 10, 0));
            Put(l, 'h', "objects", new Say().B(27, 127).Object(76, 3).B(27, 0).Object(-1));
            Put(l, 'x', "actions", new Say().B(28, 3).Trigger(1).Trigger(1, 30).Trigger(1, -1));
            Put(l, 'h', "weapons", new Say().B(29, 2).S(84, 1, 2, 3, 4, 5, 6).B(255, 10, 1, 30, 100, 0).S(0, 1, 2, 3, 4, 5, 6).B(15, 10, 1, 30, 100, 0));
            Put(l, 'h', "body parts", new Say().B(30, 2).S(1, 2, 3, 4, 5, 6).B(9, 8, 1, 255, 2, 0, 1).S(1, 2, 3, 4, 5, 6).B(9, 8, 1, 3, 2, 0, 5, 77));
            Put(l, 'h', "platforms", new Say().B(31, 2).F(0.5f).B(1, 1, 255).F(0.7f).B(1, 0, 2));
            Put(l, 't', "places objects", new Say().B(32).S(1, 2, 3).B(76).B(32).S(1, 2, 3).B(0));
            Put(l, 'h', "all objects", new Say().B(33, 2).Object(5).Object(-1).Object(6, 15));
            Put(l, 'h', "new game", new Say().B(34, 0));
            Put(l, 'h', "playthrough", new Say().B(35, 2));
            Put(l, 'h', "particles", new Say().B(36, 1, 149).S(1, 2, 3, 4, 5, 6).B(1, 2, 3, 255));
            Put(l, 'x', "money", new Say().B(37).F(1234.5f));
            Put(l, 'h', "menu owner", new Say().B(38, 255));
            Put(l, 'h', "world map", new Say().B(39, 255));
            Put(l, 'h', "flags", new Say().Flags("barfight", "club4"));
            Put(l, 'h', "links", new Say().B(41, 4, 1, 2, 1, 10, 1, 2, 1, 10, 1, 2, 1, 10, 1, 2, 1, 10));
            Put(l, 'x', "ping back", new Say().B(42).S(17));
            Put(l, 'x', "ping", new Say().B(43));
            Put(l, 'h', "everyone is dead", new Say().B(44));
            Put(l, 'h', "experience", new Say().B(45, 12).B(45, 3));
            Put(l, 'h', "characters", new Say().Map(1, 2, 3));
            Put(l, 'h', "achievement", new Say().B(48).T("brute"));
            Put(l, 'x', "loaded", new Say().B(49));
            Put(l, 'h', "mode ends", new Say().B(50, 64));
            return l;
        }
        private static byte[] Packet(params byte[][] bodies)
        {
            Say s = new Say();
            for (int i = 0; i < bodies.Length; i++) s.Raw(bodies[i]);
            return s.End();
        }
        private static void KnowModes()
        {
            for (int m = 0; m < 91; m++) rules.Sent(hostGamer, false, new Say().Mode(m).End(), now);
        }

        private static void Honest()
        {
            List<Example> l = Examples();
            bool[] seen = new bool[51];
            for (int i = 0; i < l.Count; i++)
            {
                Example e = l[i];
                seen[e.Kind] = true;
                bool byHost = e.Who == 'h';
                Start(!byHost);
                if (e.Who == 't') KnowModes();
                Check(Native.Kept.Count == 0, e.Name + ", before it: " + LastLine());
                byte[] p = Packet(e.Body);
                Check(Give(byHost ? hostGamer : a, p, !byHost) == p, e.Name + " passes: " + LastLine());
                if (e.Kind != 4) Check(Native.Kept.Count == 0, e.Name + " is not logged: " + LastLine());
                if (e.Who != 'x') continue;
                Start(false);
                Check(Give(hostGamer, p, false) == p && Native.Kept.Count == 0, e.Name + " of the host passes: " + LastLine());
                Check(Give(a, p, false) == p && Native.Kept.Count == 0, e.Name + " of a client to a client passes: " + LastLine());
            }
            Start(false);
            byte[] enemies = new Say().B(28, 3).Trigger(15).Trigger(0, 2048).Trigger(4, 2303).End();
            Check(Give(hostGamer, enemies, false) == enemies, "the host acts for the enemies");
            string missing = "";
            for (int k = 0; k < 51; k++) if (!seen[k] && k != 1 && k != 8 && k != 22 && k != 46) missing += T(k) + " ";
            Check(missing.Length == 0, "kinds without an example: " + missing);
        }

        private static void WrongSender()
        {
            List<Example> l = Examples();
            byte[] loaded = new Say().B(49).Body(), ping = new Say().B(43).Body(), rest = new Say().B(49, 43).End();
            for (int i = 0; i < l.Count; i++)
            {
                Example e = l[i];
                if (e.Who == 'x') continue;
                byte[] p = Packet(loaded, e.Body, ping);
                if (e.Who == 'h')
                {
                    string blame = e.Kind == 21 || e.Kind == 29 || e.Kind == 30 || e.Kind == 36 || e.Kind == 39 ? "no fault" : "CHEATING";
                    Start();
                    Check(Equal(Give(a, p), rest) && Logged(blame), e.Name + " from a client: only that is removed, " + LastLine());
                    Start(false);
                    Check(Equal(Give(a, p, false), rest) && Logged(blame), e.Name + " from a client to a client");
                }
                else
                {
                    Start(false);
                    Check(Equal(Give(a, p, false), rest) && Logged("CHEATING"), e.Name + " to another client");
                    Check(Equal(Give(hostGamer, p, false), rest), e.Name + " from the host");
                }
            }
            Start();
            Check(Equal(Give(a, new Say().B(49, 8, 0, 0, 0, 0, 43).End()), new Say().B(49).End()) && Logged("never sends"), "a message that the game has but never sends");
            Native.Kept.Clear();
            Check(Equal(Give(a, new Say().B(49, 77, 1, 2, 3, 43).End()), new Say().B(49).End()) && Logged("unknown kind 77"), "an unknown message: the packet ends there");
            Give(a, new Say().B(77).End());
            Check(Native.Kept.Count == 1 && !Logged("CHEATING"), "it is logged once and not held against the player");
        }

        private static void Wrong(char who, string name, Say s, bool cheating = true)
        {
            Start(who != 'h');
            byte[] p = Packet(new Say().B(43).Body(), s.Body(), new Say().B(49).Body());
            byte[] r = Give(who == 'h' ? hostGamer : a, p, who != 'h');
            Check(Equal(r, new Say().B(43, 49).End()), name + " is removed, the rest stays: " + LastLine());
            Check(Logged("CHEATING") == cheating, name + ": " + LastLine());
        }
        private static Say Triggers(int n)
        {
            Say s = new Say().B(28, n);
            for (int i = 0; i < n; i++) s.Trigger(1);
            return s;
        }
        private static void Dishonest()
        {
            Wrong('t', "kind of character", new Say().PlayerUpdate(5));
            Wrong('t', "band", new Say().PlayerUpdate(0, 4));
            Wrong('t', "clothes", new Say().B(2, 0, 0).Clothes(164, 1).B(255, 255, 255));
            Wrong('t', "weapon 85", new Say().B(3).CharacterFields(8, null, 0, 0x44, 85));
            Wrong('t', "weapon -1", new Say().B(3).CharacterFields(8, null, 0, 0x44, -1));
            Wrong('t', "weapon 2080", new Say().B(3).CharacterFields(8, null, 0, 0x44, 2080));
            Wrong('t', "weapon 2304", new Say().B(3).CharacterFields(8, null, 0, 0x48, 2304));
            Wrong('t', "grabs character 16", new Say().B(3).CharacterFields(8, null, 1, 0x40, 0, 16));
            Wrong('t', "grabs character -1", new Say().B(3).CharacterFields(8, null, 1, 0x40, 0, 255));
            Wrong('t', "finishes off character 16", new Say().B(3).CharacterFields(8, null, 8, 0x40, 0, 16));
            Wrong('t', "a player with an enemy's fields", new Say().Character(8, null, 4));
            Wrong('t', "animation 198", new Say().Character(198, null), false);
            Wrong('t', "spell 9", new Say().Stats(3, 3, 9));
            Wrong('t', "level 101", new Say().Stats(101));
            Wrong('t', "level -1", new Say().Stats(-1));
            Wrong('t', "two menus", new Say().B(6, 3, 1, 2, 12).I(5).B(1), false);
            Wrong('h', "mode 91", new Say().B(9, 91));
            Wrong('t', "mode 91 of a client", new Say().B(11, 91));
            Wrong('t', "a mode the host is not in", new Say().ClientMode(8), false);
            Wrong('h', "13 enemies", new Say().Enemies(13, 3));
            Wrong('h', "a player as enemy", new Say().Enemies(2, 3));
            Wrong('h', "a level name with a path", new Say().B(13, 3).T("../x").B(1));
            Wrong('h', "object kind 77", new Say().OpenMap("hell", "", 1, 77));
            Wrong('h', "item place 64", new Say().B(15, 1, 64).Relic(1));
            Wrong('h', "relic 100", new Say().B(17, 1).Relic(100));
            Wrong('h', "item 22", new Say().B(17, 1).Item(22));
            Wrong('h', "for character 4", new Say().B(17, 4).Relic(1));
            Wrong('h', "kind of item 5", new Say().B(17, 1).Place().B(5));
            Wrong('t', "picks up place 64", new Say().B(16, 64));
            Wrong('t', "drops relic -1", new Say().B(18).Relic(-1));
            Wrong('t', "drops clothes with 17 layers", new Say().B(18).LootClothes(17));
            Wrong('t', "to the map as character 4", new Say().B(20, 4));
            Wrong('t', "place 1024 on the map", new Say().B(22, 1).S(1, 2).B(0, 0).S(1024, 0));
            Wrong('t', "revives character 4", new Say().B(23, 4));
            Wrong('t', "teams up with character 4", new Say().B(24, 4));
            Wrong('h', "a team with character 4", new Say().B(25, 1, 4));
            Wrong('h', "object 128", new Say().B(27, 128).Object(1));
            Wrong('h', "carried by character 16", new Say().B(27, 12).Object(1, 16));
            Wrong('t', "129 actions", Triggers(129));
            Wrong('t', "an action with weapon 100", new Say().B(28, 1).Trigger(1, 100));
            Wrong('t', "an action of kind 2", new Say().B(28, 1).Trigger(1, -2, 2));
            Wrong('h', "an action of character 16", new Say().B(28, 1).Trigger(16));
            Wrong('h', "weapon 85 on the ground", new Say().B(29, 1).S(85, 1, 2, 3, 4, 5, 6).B(255, 10, 1, 30, 100, 0));
            Wrong('h', "5 platforms", new Say().B(31, 5).Raw(new byte[35]));
            Wrong('t', "places object kind 77", new Say().B(32).S(1, 2, 3).B(77));
            Wrong('h', "playthrough 3", new Say().B(35, 3));
            Wrong('h', "particle 150", new Say().B(36, 1, 150).S(1, 2, 3, 4, 5, 6).B(1, 2, 3, 255));
            Wrong('t', "money that is no number", new Say().B(37).F(float.NaN));
            Wrong('h', "experience level 100", new Say().B(45, 100));
            Wrong('h', "menu owner 9", new Say().B(39, 9), false);
            Wrong('h', "5 links", new Say().B(41, 5).Raw(new byte[20]));
            Wrong('h', "characters with a wrong kind", new Say().B(47, 1, 2, 3, 7, 0, 0, 0, 0));
            Start();
            byte[] drop = new Say().B(18).Relic(1).Body();
            Check(Equal(Give(a, Packet(drop, drop, drop)), Packet(drop)), "the game drops one thing per packet");
        }

        private static void Batches()
        {
            Start();
            byte[] good1 = new Say().B(28, 1).Trigger(1).Character(5, null).PlayerUpdate(0).Body();
            byte[] bad = new Say().B(34, 1).Body(), xp = new Say().B(45, 40).Body();
            byte[] good2 = new Say().B(37).F(50f).Body();
            Check(Equal(Give(a, Packet(good1, bad, good2)), Packet(good1, good2)), "one in the middle");
            Check(Equal(Give(a, Packet(bad, good1, xp, xp, good2, bad)), Packet(good1, good2)), "first, two together, and last");
            Check(Equal(Give(a, Packet(bad)), new Say().End()), "nothing else: an empty packet stays");
            byte[] all = Packet(good1, good2);
            Check(Give(a, all) == all, "a good packet is passed on as it is");
            byte[] more = new Say().Raw(good1).B(1, 34, 1).Open();
            Check(Give(a, more) == more, "the game does not read what follows the end");
            // a long one with everything a host sends in one go, and the 255 that the game writes after message 14
            Start(false);
            List<Example> l = Examples();
            Say s = new Say();
            bool[] once = new bool[51];
            for (int i = 0; i < l.Count; i++)
            {
                if (l[i].Who == 't' || l[i].Kind == 4 || once[l[i].Kind]) continue;
                once[l[i].Kind] = true;
                s.Raw(l[i].Body);
                if (l[i].Kind == 14) s.B(255);
            }
            all = s.End();
            Check(Give(hostGamer, all, false) == all && Native.Kept.Count == 0, "all the host's messages in one packet of " + T(all.Length) + " bytes: " + LastLine());
        }

        private static void CutOff()
        {
            List<Example> l = Examples();
            int passed = 0;
            for (int i = 0; i < l.Count; i++)
            {
                bool byHost = l[i].Who == 'h';
                bool several = l[i].Kind == 17 || l[i].Kind == 27 || l[i].Kind == 32 || l[i].Kind == 45;      // two messages: the first may stay
                byte[] front = new Say().B(l[i].Kind == 43 ? 49 : 43).Body();      // another kind
                byte[] whole = Packet(front, l[i].Body);
                for (int n = 0; n < whole.Length; n++)
                {
                    if (whole.Length > 600 && n % 37 != 0) continue;
                    Start(!byHost);
                    if (l[i].Who == 't') KnowModes();
                    byte[] cut = new byte[n];
                    Array.Copy(whole, cut, n);
                    byte[] r = Give(byHost ? hostGamer : a, cut, !byHost);
                    if (n == 0) Check(r == null, "an empty packet");
                    else if (n == 1) Check(Equal(r, new Say().End()), "only the state");
                    else if (n == whole.Length - 1) Check(Equal(r, whole), l[i].Name + ": the end is put back");
                    else if (!several && !Equal(r, Packet(front))) Check(false, l[i].Name + " cut to " + T(n) + " of " + T(whole.Length) + " bytes");
                    passed++;
                    Check((Native.Kept.Count == 1 || l[i].Kind == 4) && !Logged("CHEATING"), l[i].Name + " cut to " + T(n) + ": " + LastLine());
                }
            }
            Tests.Note(T(passed) + " shortened packets");
        }

        private static void RandomPackets()
        {
            Random random = new Random(77);
            List<Example> l = Examples();
            int same = 0;
            for (int round = 0; round < 60000; round++)
            {
                bool atHost = round % 2 == 0;
                byte[] p;
                if (round % 3 == 0)
                {
                    p = new byte[random.Next(120)];
                    for (int i = 0; i < p.Length; i++) p[i] = (byte)(random.Next(3) == 0 ? random.Next(256) : random.Next(51));
                }
                else
                {
                    p = Packet(l[random.Next(l.Count)].Body, l[random.Next(l.Count)].Body, l[random.Next(l.Count)].Body);
                    for (int n = random.Next(4); n > 0; n--) p[random.Next(p.Length)] = (byte)random.Next(256);
                }
                Start(atHost);
                byte[] r = Give(atHost ? a : hostGamer, p, atHost);
                if (r == null) continue;
                if (r == p) { same++; continue; }
                // what is left must be a packet that has nothing more to remove
                Start(atHost);
                if (Give(atHost ? a : hostGamer, r, atHost) != r) { Check(false, "round " + T(round) + ": checked again, more is removed: " + LastLine()); return; }
            }
            Tests.Note(T(same) + " of 60000 passed unchanged");
        }

        private static void Animations()
        {
            int[][] two = { new int[] { 56, 59, 171, 172 }, new int[] { 55, 56, 167 }, new int[] { 56, 57, 164 }, new int[] { 56, 57, 160 }, new int[] { 56, 59, 172 } };
            int[] one = { 80, 87, 88, 88, 80 };
            for (int c = 0; c < 5; c++)
            {
                Start();
                Give(a, new Say().PlayerUpdate(c).End());
                for (int animation = 0; animation < 177; animation++)
                {
                    int tail = animation == one[c] ? 1 : 0;
                    for (int i = 0; i < two[c].Length; i++) if (two[c][i] == animation) tail = 2;
                    byte[] t = new byte[tail];
                    for (int i = 0; i < tail; i++) t[i] = (byte)(tail == 1 ? 2 : 40 + i);
                    byte[] p = new Say().Character(animation, t).PlayerUpdate(c).End();
                    Check(Give(a, p) == p, "character " + T(c) + ", animation " + T(animation) + ": " + LastLine());
                    // a new game, hidden where another character would have two more bytes
                    byte[] hidden = new Say().Character(animation, t).B(34, 1).PlayerUpdate(c).End();
                    Check(Equal(Give(a, hidden), p), "a message hidden behind animation " + T(animation) + " of character " + T(c));
                    now += 10 * NetTransport.Second;
                }
            }
        }

        private static void WriteClothes()
        {
            PacketWriter w = new PacketWriter();
            int[] layers = { 2, 1, 3 };
            w.Write(layers.Length);
            for (int i = 0; i < layers.Length; i++)
            {
                w.Write(i);
                w.Write(false);
                w.Write(layers[i]);
                for (int k = 0; k < layers[i]; k++) { w.Write("layer"); w.Write(new byte[48]); }
                w.Write("Hat " + T(i));
                w.Write(1);
                w.Write(0);
            }
            byte[] d = w.ToArray();
            using (FileStream f = File.Create(Game + "clothes/master.zcm")) f.Write(d, 0, d.Length);
        }
        private static void ClothesLayers()
        {
            WriteClothes();
            Start(true, true, Game);
            byte[] p = new Say().B(2, 15, 0).Clothes(0, 2).Clothes(1, 1).B(255).Clothes(2, 3).B(49).End();
            Check(Give(a, p) == p && Native.Kept.Count == 0, "clothes with their own number of layers: " + LastLine());
            p = new Say().B(2, 15, 0).Clothes(0, 1).B(255, 255, 255, 49).End();
            Check(Equal(Give(a, p), new Say().B(49).End()), "another number would make the game lose its place");
            Check(Logged("no fault") && !Logged("CHEATING"), "it may happen to an honest player: " + LastLine());
            Start();
            p = new Say().B(2, 15, 0).Clothes(0, 5).B(255, 255, 255).End();
            Check(Give(a, p) == p, "without the game's file the number is not checked");
        }

        private static void OwnCharacter()
        {
            byte[] mine = new Say().B(28, 1).Trigger(1).End(), other = new Say().B(28, 2).Trigger(1).Trigger(2).End(), empty = new Say().End();
            Start();
            Check(Give(a, mine) == mine, "his own");
            Check(Equal(Give(a, other), empty) && Logged("CHEATING"), "another player's: " + LastLine());
            Check(Equal(Give(a, OnMap(2)), empty), "on the map too");
            Check(Equal(Give(a, OnMap(3)), empty), "and a character that is nobody's");
            // who has just joined may not have heard yet which one he is
            Start(true, false);
            Check(Give(a, OnMap(0)) != null && !Logged("CHEATING"), "before the host has given out the characters");
            rules.Sent(hostGamer, false, new Say().Map(1, 2, 3).End(), now);
            Check(Equal(Give(a, OnMap(0)), empty) && !Logged("CHEATING"), "what he sent before he knew is dropped without blame");
            byte[] p = OnMap(1);
            Check(Give(a, p) == p, "then he knows");
            Check(Equal(Give(a, OnMap(0)), empty) && Logged("CHEATING"), "and has no excuse any more");
            // the characters are given out again
            Start();
            rules.Sent(hostGamer, false, new Say().Map(1, 3, 2).End(), now);
            Check(Equal(Give(a, OnMap(1)), empty) && !Logged("CHEATING"), "the old number after a change");
            p = OnMap(2);
            Check(Give(a, p) == p, "the new one");
        }

        private static void Flags()
        {
            byte[] empty = new Say().End();
            Start(false);
            byte[] p = new Say().Flags("a1", "b2", "a1").End();
            Check(Give(hostGamer, p, false) == p, "some flags");
            string[] bad = { "***wongame***", "#home#|1|2|3", "a b", "x\n", "0123456789012345678901234567890123" };
            for (int i = 0; i < bad.Length; i++)
                Check(Equal(Give(hostGamer, new Say().Flags("ok", bad[i], "b2").B(49).End(), false), new Say().B(49).End()), "flag number " + T(i));
            Start(false);
            int refused = -1;
            for (int i = 0; i < 300 && refused < 0; i++)
            {
                p = new Say().Flags("flag" + T(i)).End();
                if (Give(hostGamer, p, false) != p) refused = i;
            }
            Check(refused == 128, "new flags are refused after " + T(refused));
            p = new Say().Flags("flag5", "flag127").End();
            Check(Give(hostGamer, p, false) == p, "known ones still pass");
            string[] many = new string[12500];
            for (int i = 0; i < many.Length; i++) many[i] = "f" + T(i);
            Check(Give(hostGamer, new Say().Flags(many).End(), false) == null, "a packet with 12500 flags is too long");
            // flags of one level
            Start(false);
            string[] level = new string[250];
            for (int i = 0; i < 250; i++) level[i] = "door" + T(i);
            for (int round = 0; round < 12; round++)
            {
                p = new Say().Script(level).End();
                Check(Give(hostGamer, p, false) == p, "250 level flags, round " + T(round));
                if (round % 4 == 3) Give(hostGamer, new Say().B(13, 3).T("street").B(0).End(), false);
            }
            for (int round = 0; round < 4; round++) Give(hostGamer, new Say().Script(level).End(), false);
            Check(Equal(Give(hostGamer, new Say().Script("x").End(), false), empty), "more than 1000 in one level");
        }

        private static void LevelNames()
        {
            WriteClothes();      // so that the game's folder counts as found
            using (FileStream f = File.Create(Game + "map/data/castleshops.zax")) f.WriteByte(1);
            Start(true, true, Game);
            byte[] p = new Say().B(19).T("castleshops").End(), empty = new Say().End();
            Check(Give(a, p) == p, "a level that exists: " + LastLine());
            Check(Equal(Give(a, new Say().B(19).T("nosuchlevel").End()), empty), "one that does not");
            string[] bad = { "", "*exittoworldmap*", "../castleshops", "castle\0", "a/b", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" };
            for (int i = 0; i < bad.Length; i++) Check(Equal(Give(a, new Say().B(19).T(bad[i]).End()), empty), "level name number " + T(i));
        }

        private static void FormerHost()
        {
            // The game of a player whose own session ended in a fight still has things to send as a host,
            // and as a client it never stops sending the weapons and body parts.
            Start(true, false);
            rules.Sent(hostGamer, false, new Say().Map(1, 2, 3).End(), now);
            byte[] body = new Say().Character(5, null).PlayerUpdate(0).Body();
            byte[] old = new Say().B(28, 2).Trigger(0).Trigger(7).B(36, 1, 20).S(1, 2, 3, 4, 5, 6).B(1, 2, 3, 255).Body();
            byte[] always = new Say().B(39, 0).B(21).T("hell").B(30, 0, 29, 0).Body();
            Check(Equal(Give(a, Packet(old, body, always)), Packet(body)), "what is left of the old session is removed");
            for (int i = 0; i < 20000; i++)
            {
                now += NetTransport.Second / 20;
                if (!Equal(Give(a, Packet(body, always)), Packet(body))) { Check(false, "packet " + T(i)); return; }
            }
            Check(!rules.Guilty(2) && !Logged("CHEATING") && !Logged("score"), "and never counts: " + LastLine());
            Check(Native.Kept.Count <= 41, T(Native.Kept.Count) + " log lines");
        }

        private static void Rates()
        {
            // an honest player: 20 packets a second to each of three others, for ten minutes, with the
            // host busy loading for 30 s now and then
            Start();
            byte[] p = new Say().B(28, 2).Trigger(1).Trigger(1).Character(5, null).PlayerUpdate(0).End();
            int lost = 0;
            for (int second = 0; second < 600; second++)
            {
                int behind = second % 100 == 50 ? 30 : 1;
                now += behind * NetTransport.Second;
                for (int i = 0; i < 60 * behind; i++) if (Give(a, p) != p) lost++;
            }
            Check(lost == 0, T(lost) + " packets of an honest player were dropped");
            Check(Native.Kept.Count == 0, LastLine());
            // a flood
            int passed = 0, k = 0;
            for (; k < 100000 && !rules.Guilty(2); k++) { if (Give(a, p) != null) passed++; if (k % 100 == 99) now += NetTransport.Second / 60; }
            Check(passed <= 4600, T(passed) + " packets of a flood pass");
            Check(rules.Guilty(2) && !rules.Guilty(3), "that player is guilty after " + T(k) + ", the other is not");
            // few, but huge
            Start(false);
            byte[] huge = new byte[65000];
            huge[1] = 1;
            passed = 0;
            for (int i = 0; i < 2000; i++) if (Give(hostGamer, huge, false) != null) passed++;
            Check(passed > 200 && passed < 300, T(passed) + " packets of 65 KB at once");
            Start(false);
            huge = new byte[65537];
            huge[1] = 1;
            Check(Give(hostGamer, huge, false) == null, "a packet above the limit");
        }

        private static void Score()
        {
            byte[] cheat = new Say().B(34, 1).End(), cut = new Say().B(37).Open();
            Start();
            int n = 0;
            while (!rules.Guilty(2) && n < 1000) { Give(a, cheat); n++; now += NetTransport.Second / 20; }
            Check(n >= 20 && n <= 24, "cheating in every packet: guilty after " + T(n));
            Start();
            for (int i = 0; i < 1000; i++) { Give(a, cheat); now += 5 * NetTransport.Second; }
            Check(!rules.Guilty(2), "once in 5 s is only dropped");
            Start();
            n = 0;
            while (!rules.Guilty(2) && n < 1000) { Give(a, cheat); n++; now += NetTransport.Second; }
            Check(n > 20 && n < 40, "once a second: guilty after " + T(n) + " s");
            Start();
            n = 0;
            while (!rules.Guilty(2) && n < 1000) { Give(a, cut); n++; now += NetTransport.Second / 20; }
            Check(n >= 80 && n < 100, "damaged packets: guilty after " + T(n));
            Start();
            byte[] menus = new Say().B(6, 3, 1, 2, 12).I(5).B(1).End();
            for (int i = 0; i < 20000; i++) { Give(a, menus); now += NetTransport.Second / 20; }
            Check(!rules.Guilty(2) && Native.Kept.Count <= 41, "what may happen to an honest player never counts");
            // the id of a machine is used again
            Start();
            for (int i = 0; i < 30; i++) Give(a, cheat);
            rules.NewMachine(2, now);
            Check(!rules.Guilty(2), "a new machine begins at zero");
        }

        private static void Watched(string expected, bool byHost, params Say[] says)
        {
            Start(!byHost);
            NetworkGamer from = byHost ? hostGamer : a;
            for (int i = 0; i < says.Length; i++)
            {
                byte[] p = says[i].End();
                Check(Give(from, p, !byHost) == p, expected + ": passes");
            }
            Check(Logged("watch: " + from.Gamertag) && Logged(expected) && !Logged("CHEATING"), expected + " is logged: " + LastLine());
        }
        private static void WatchOnly()
        {
            Watched("-5 dollars", false, new Say().B(37).F(-5f));
            Watched("dollars at once", false, new Say().B(37).F(100f), new Say().B(37).F(90000f));
            Watched("level 60", false, new Say().Stats(60));
            Watched("from level 5 to 12", false, new Say().Stats(5), new Say().Stats(12));
            Watched("a skill of 900", false, new Say().Stats(5, 900));
            Watched("for the map as character 2", false, new Say().B(20, 2));
            Watched("away from his character", false, new Say().Character(5, null), new Say().B(28, 1).S(9000, 700, 0).B(10, 1).S(3).B(1, 0));
            Watched("level 77", true, new Say().B(45, 77));
            Watched("new game number 2", true, new Say().B(34, 0), new Say().B(34, 0));
            Watched("doors opened", false, new Say().B(19).T("street"), new Say().B(19).T("street"), new Say().B(19).T("street"), new Say().B(19).T("street"));
            // the original game sends this one for ever once a client has left for the map
            Start();
            byte[] p = new Say().B(20, 1).End();
            bool ok = true;
            for (int i = 0; i < 20000; i++) { if (Give(a, p) != p) ok = false; now += NetTransport.Second / 20; }
            Check(ok && Native.Kept.Count == 0, "leaving for the map, over and over: " + LastLine());
            Start();
            p = new Say().B(37).F(-5f).End();
            for (int i = 0; i < 20000; i++) { Give(a, p); now += NetTransport.Second / 20; }
            Check(Native.Kept.Count <= 41, T(Native.Kept.Count) + " log lines");
        }

        private static void OwnMessages()
        {
            Start();
            rules.Sent(hostGamer, false, new Say().Enemies(5).B(34, 1).End(), now);
            Check(Native.Kept.Count == 0, "what the host sends itself is in order: " + LastLine());
            byte[] p = new Say().B(16, 1).End();
            rules.Sent(hostGamer, false, p, now);
            Check(Logged("OWN ") && !Logged("CHEATING") && !rules.Guilty(1), "a complaint about one's own game is marked: " + LastLine());
            for (int i = 0; i < 1000; i++) rules.Sent(hostGamer, false, p, now);
            Check(Native.Kept.Count <= 20 && !rules.Guilty(1), "and stays quiet");
        }

        private static void Bans()
        {
            NetBans bans = new NetBans();
            bans.Add(new NetIdentity(10, 5));
            Check(bans.Contains(new NetIdentity(10, 99)) && bans.Contains(new NetIdentity(11, 5)), "by address and by token");
            Check(!bans.Contains(new NetIdentity(11, 0)) && !bans.Contains(new NetIdentity(12, 6)), "nobody else");
            NetIdentity x = new NetIdentity(20, 7), y = new NetIdentity(21, 8), z = new NetIdentity(20, 9);
            x.Account = "x";
            y.Account = "x";
            z.Account = "z";
            bans.Add(x);
            Check(bans.Contains(y), "an account at another address");
            Check(!bans.Contains(z), "another account at the same address");
            for (uint i = 0; i < 1000; i++) bans.Add(new NetIdentity(1000 + i, 1000000 + i));
            Check(bans.Contains(new NetIdentity(1999, 0)), "a long list keeps the newest");
        }

        // ---- sessions

        /// <summary>The game's part of a machine: 20 packets a second to each other machine, as the game sends them.</summary>
        private sealed class Talk
        {
            internal byte[] Extra;         // messages added to every packet, or to one in Every
            internal int Every = 1;
            internal NetworkGamer Only;    // add them only for this player
            internal bool Quiet;
            internal int Packets, Wrong, Cheats;
            internal readonly Dictionary<string, int> Last = new Dictionary<string, int>();      // the newest number from each player
            private int frames, reliables;
            private readonly PacketReader reader = new PacketReader();
            private readonly PacketWriter writer = new PacketWriter();

            internal void Frame(Node n)
            {
                if (n.Session == null || n.Session.IsDisposed || !n.InSession) return;
                LocalNetworkGamer me = n.Session.LocalGamers[0];
                while (me.IsDataAvailable) Read(me);
                if (!Quiet && ++frames % 3 == 0) Send(n, me);
            }

            private void Read(LocalNetworkGamer me)
            {
                NetworkGamer from;
                me.ReceiveData(reader, out from);
                byte[] d = reader.ReadBytes(reader.Length);
                Packets++;
                // the packets begin with a ping back that carries a number, odd in the reliable ones
                if (d.Length < 5 || d[1] != 42 || d[d.Length - 1] != 1) { Wrong++; return; }
                int number = d[2] | (d[3] << 8), last;
                if ((number & 1) == 1)
                {
                    if (Last.TryGetValue(from.Gamertag, out last) && number != last + 2) Wrong++;
                    Last[from.Gamertag] = number;
                }
                for (int i = 1; i < d.Length - 1; i++) if (d[i] == 34 && d[i + 1] == 199) Cheats++;      // only a cheater here sends these two
            }

            private void Send(Node n, LocalNetworkGamer me)
            {
                bool host = me.IsHost, reliable = frames % 2 == 0;
                if (reliable) reliables++;
                foreach (NetworkGamer to in n.Session.RemoteGamers)
                {
                    Say s = new Say().B(42).S(reliable ? reliables * 2 - 1 : 0);
                    if (host && reliable)
                    {
                        int[] map = new int[4];
                        for (int i = 0; i < n.Session.AllGamers.Count; i++) map[Slot(n.Session.AllGamers[i])] = n.Session.AllGamers[i].Id;
                        s.Map(map);
                    }
                    if (frames % 4 == 0) s.B(28, 2).Trigger(Slot(me)).Trigger(Slot(me), 12);
                    s.Character(frames % 100 < 30 ? 5 : 60, null, frames % 5 == 0 ? 8 : 0, frames % 7 == 0 ? 0x4C : 0x40).PlayerUpdate(0);
                    if (host)
                    {
                        s.Mode(frames / 600 % 91).Enemies(frames / 200 % 13).B(41, 0);
                        if (frames % 60 == 0) s.Script("flag" + T(frames / 1000)).B(45, 12);
                        if (frames % 600 == 0) s.OpenMap("street", "hell", 100).B(255).Flags("f" + T(frames / 3000));
                    }
                    else if (to.IsHost)
                    {
                        if (frames % 300 == 0) s.B(16, 3).B(18).Food();
                        if (frames % 300 == 150) s.B(32).S(1, 2, 3).B(7);
                    }
                    if (frames % 600 == 0) s.Stats(5).B(2, 0, 0).Clothes(3, 2).B(255, 255, 255).B(6, 1, 2, 3).B(37).F(100f);
                    if (Extra != null && frames / 3 % Every == 0 && (Only == null || Only == to)) s.Raw(Extra);
                    writer.Write(s.End());
                    me.SendData(writer, reliable ? SendDataOptions.ReliableInOrder : SendDataOptions.InOrder, to);
                }
            }
            /// <summary>Whose character is which: after the digit at the end of the name.</summary>
            private static int Slot(NetworkGamer g) { return (g.Gamertag[g.Gamertag.Length - 1] - '0') & 3; }
        }

        /// <summary>A lobby of machines that talk like the game, under the rules.</summary>
        private static Talk[] Play(int players, int seed, out Node[] n)
        {
            World.Reset(seed);
            NetRules.Enabled = true;
            NetRules.WatchOnly = false;
            NetRules.Folder = "none/";
            Native.Kept = new List<string>();
            Talk[] t = new Talk[players];
            n = new Node[players];
            for (int i = 0; i < players; i++)
            {
                t[i] = new Talk();
                n[i] = new Node("p" + T(i));
                n[i].Game = t[i].Frame;
            }
            n[0].Host();
            for (int i = 1; i < players; i++)
            {
                n[i].QuickMatch();
                Node joining = n[i];
                Check(World.RunUntil(delegate { return joining.State == Node.Client; }, 8000), joining.Name + " joins");
            }
            World.Run(500);
            Tests.CheckTogether(n, players);
            return t;
        }
        private static string RuleLine()
        {
            for (int i = 0; i < Native.Kept.Count; i++) if (Native.Kept[i].IndexOf("rules: ") >= 0 && Native.Kept[i].IndexOf("not checked") < 0) return Native.Kept[i];
            return "";
        }

        private static void CheckHonest(Node[] n, Talk[] t, int seconds)
        {
            for (int i = 0; i < t.Length; i++) t[i].Quiet = true;
            World.Run(5000);
            Tests.CheckTogether(n, n.Length);
            Check(RuleLine().Length == 0, "the rules complain about honest players: " + RuleLine());
            for (int i = 0; i < n.Length; i++)
            {
                Check(t[i].Wrong == 0, n[i].Name + " missed " + T(t[i].Wrong) + " reliable packets");
                Check(t[i].Last.Count == n.Length - 1 && t[i].Packets > seconds * 5 * (n.Length - 1), n[i].Name + " heard " + T(t[i].Packets) + " packets from " + T(t[i].Last.Count) + " players");
                Check(n[i].Error.Length == 0, n[i].Error);
            }
        }
        private static void HonestPlay()
        {
            for (int players = 2; players <= 4; players++)
            {
                Node[] n;
                Talk[] t = Play(players, 300 + players, out n);
                World.Run(1000);
                n[0].StartGame();
                World.Run(300000);
                CheckHonest(n, t, 300);
            }
        }
        private static void HonestPlayBadNetwork()
        {
            for (int seed = 1; seed <= 4; seed++)
            {
                Node[] n;
                Talk[] t = Play(4, 310 + seed, out n);
                World.Loss = 5 * seed;
                World.Duplicate = 10;
                World.MaxDelayMs = 25 * seed;
                World.Run(20000);
                n[seed % 4].Stall(25000);      // loads a level
                World.Run(30000);
                n[0].Stall(20000);
                n[1].Stall(27000);
                World.Run(60000);
                World.Loss = 0;
                CheckHonest(n, t, 40);
            }
        }

        private static void CheaterRemoved()
        {
            Node[] n;
            Talk[] t = Play(3, 320, out n);
            t[2].Extra = new Say().B(34, 199).Body();      // "a new game", as only the host may say
            World.Run(5000);
            Check(n[2].State == Node.Ended, "the cheater is out of the session");
            Check(t[0].Cheats + t[1].Cheats == 0, "nobody's game has seen the message");
            Tests.CheckTogether(new Node[] { n[0], n[1] }, 2);
            Check(Logged("REMOVED and banned"), "the host logs it");
            // he comes back at once, then from another port
            t[2].Extra = null;
            for (int round = 0; round < 2; round++)
            {
                n[2].Port = 3174 + round;
                n[2].QuickMatch();
                World.Run(9000);
                Check(n[2].State == Node.Hosting && n[2].Players == 1, "he finds no session but his own, round " + T(round));
                n[2].Leave();
            }
            // he knows the session and sends a Join without searching
            Node c = new Node("c3");
            Talk talk = new Talk();
            c.Game = talk.Frame;
            c.QuickMatch();
            Check(World.RunUntil(delegate { return c.State == Node.Client; }, 8000), "somebody else can still join");
            byte[] join = Join(n[0]);
            bool refused = false;
            World.Filter = delegate (Packet p) { if (p.Data[4] == 5 && p.ToIp == n[2].Ip) refused = true; return true; };
            World.Send(n[2].Ip, n[2].Port, n[0].Ip, n[0].Port, join, join.Length);
            World.Run(1000);
            World.Filter = null;
            Check(refused, "he is refused");
            World.Run(10000);
            Tests.CheckTogether(new Node[] { n[0], n[1], c }, 3);
            Check(t[0].Wrong + t[1].Wrong + talk.Wrong == 0, "the others play on undisturbed");
            // the ban ends with the session
            n[1].Leave();
            c.Leave();
            n[0].Leave();
            World.Run(500);
            n[0].Host();
            n[2].Port = 3174;
            n[2].QuickMatch();
            World.Run(5000);
            Check(n[2].State == Node.Client, "the host's next session is open to him");
        }

        /// <summary>Watch-only: the same cheater stays, the others' games get what he sends, and the log says so once.</summary>
        private static void OnlyWatching()
        {
            Node[] n;
            Talk[] t = Play(3, 320, out n);
            NetRules.WatchOnly = true;
            t[2].Extra = new Say().B(34, 199).Body();
            World.Run(20000);
            Tests.CheckTogether(n, 3);
            int lines = 0;
            for (int i = 0; i < Native.Kept.Count; i++) if (Native.Kept[i].StartsWith("p0: net: rules: WOULD REMOVE machine 3")) lines++;
            Check(lines == 1 && !Logged("REMOVED") && !Logged("LEAVING"), "the host logs it once: " + T(lines));
            Check(t[0].Cheats > 0 && t[1].Cheats > 0, "nothing is taken out");
            Check(t[0].Wrong + t[1].Wrong + t[2].Wrong == 0, "nothing is lost");
            t[2].Extra = null;
            t[2].Quiet = true;
            // one whose game never speaks stays, too
            Node c = new Node("c3");
            Talk quiet = new Talk();
            quiet.Quiet = true;
            c.Game = quiet.Frame;
            c.QuickMatch();
            Check(World.RunUntil(delegate { return c.State == Node.Client; }, 8000), "c joins");
            World.Run(70000);
            Check(c.State == Node.Client && Logged("WOULD REMOVE machine 4: it does not play"), "a silent machine is only logged");
        }

        /// <summary>The cheater writes a player's address on his packets: the ban must not hit that player.</summary>
        private static void BanHitsNobodyElse()
        {
            Node[] n;
            Talk[] t = Play(3, 321, out n);
            uint real = n[2].Ip, victim = 0x0A0000F0u;
            World.Filter = delegate (Packet p) { if (p.FromIp == real) p.FromIp = victim; return true; };
            World.Run(5000);
            t[2].Extra = new Say().B(34, 199).Body();
            World.Run(5000);
            World.Filter = null;
            Check(Logged("REMOVED and banned"), "he is removed");
            byte[] join = Join(n[0]);
            World.Send(victim, 3174, n[0].Ip, n[0].Port, join, join.Length);
            World.Run(500);
            Check(n[0].Players == 3, "the player at that address can join: " + T(n[0].Players));
            World.Run(9000);
            join = Join(n[0]);
            World.Send(real, 3175, n[0].Ip, n[0].Port, join, join.Length);
            World.Run(500);
            Check(n[0].Players == 2, "the cheater cannot: " + T(n[0].Players));
        }

        private static void RareCheating()
        {
            Node[] n;
            Talk[] t = Play(2, 325, out n);
            t[1].Extra = new Say().B(34, 199).Body();
            t[1].Every = 120;
            World.Run(120000);
            Check(t[0].Cheats == 0, "the game never sees it");
            Tests.CheckTogether(n, 2);
            Check(t[0].Wrong == 0, "the rest of the packets arrives: " + T(t[0].Wrong));
        }

        private static void NotPassedOn()
        {
            // only for the other client: the host must look at what it passes on
            Node[] n;
            Talk[] t = Play(3, 330, out n);
            t[2].Extra = new Say().B(34, 199).Body();
            for (int i = 0; i < n[2].Session.AllGamers.Count; i++) if (n[2].Session.AllGamers[i].Gamertag == "p1") t[2].Only = n[2].Session.AllGamers[i];
            World.Run(5000);
            // p1 checks what it gets as well, so its game would not see it: but p1 would complain
            Check(Logged("p0: net: rules: machine 3 CHEATING"), "the host finds it: " + RuleLine());
            Check(!Logged("p1: net: rules:") && t[1].Cheats == 0, "the host passes nothing of it on");
            Check(n[2].State == Node.Ended, "and removes the sender");
            Tests.CheckTogether(new Node[] { n[0], n[1] }, 2);
        }

        private static void BadHost()
        {
            Node[] n;
            Talk[] t = Play(3, 335, out n);
            t[0].Extra = new Say().Flags("#home#|1|2|3").Body();
            World.Run(5000);
            for (int i = 1; i < 3; i++) Check(n[i].State == Node.Ended && n[i].Error.Length == 0, n[i].Name + " leaves the host: " + n[i].Error);
            Check(Logged("LEAVING"), "and logs it");
        }

        private static void Pretending()
        {
            // the cheater's machine marks its packets as another player's
            Node[] n;
            Talk[] t = Play(3, 340, out n);
            byte other = 0, self = 0;
            for (int i = 0; i < n[2].Session.AllGamers.Count; i++)
            {
                if (n[2].Session.AllGamers[i].Gamertag == "p1") other = n[2].Session.AllGamers[i].Id;
                if (n[2].Session.AllGamers[i].Gamertag == "p2") self = n[2].Session.AllGamers[i].Id;
            }
            Check(other != 0 && self != 0 && self != other, "both are known");
            byte[] text = new Say().B(42).S(9999).End(), m = new byte[text.Length + 3];
            m[0] = 1;                                  // game data
            m[1] = other;
            m[2] = n[0].Session.LocalGamers[0].Id;
            Array.Copy(text, 0, m, 3, text.Length);
            for (int i = 0; i < 60 && n[2].State == Node.Client; i++)
            {
                Native.Node = n[2];
                n[2].Session.connections[0].SendReliable(m);
                Native.Node = null;
                World.Run(50);
            }
            World.Run(1000);
            Check(n[2].State == Node.Ended, "he is removed");
            Tests.CheckTogether(new Node[] { n[0], n[1] }, 2);
            Check(t[0].Wrong == 0, "nothing of it was taken for the other player's");
        }

        private static byte[] Join(Node host) { return Tests.Joining(host, Tests.JoinText(1, 0, "ghost")).Join; }

        private static void Places()
        {
            Node[] n;
            Play(2, 345, out n);
            // machines that never answer, at one address and at several
            for (int round = 0; round < 2; round++)
            {
                for (int i = 0; i < 4; i++)
                {
                    byte[] d = Join(n[0]);
                    World.Send(0x0A000080u + (uint)(round == 0 ? 0 : i), 4000 + i, n[0].Ip, n[0].Port, d, d.Length);
                    World.Run(20);      // the host does two key exchanges in a frame
                }
                World.Run(1000);
                Check(n[0].Players == 4, "they take places at first: " + T(n[0].Players));
                World.Run(2600);
                Check(n[0].Players == 2, "and lose them within 3.6 s: " + T(n[0].Players));
            }
            // one that repeats its Join and never answers
            bool gone = false, there = false;
            byte[] again = Join(n[0]);
            for (int i = 0; i < 40; i++)
            {
                World.Send(0x0A000090u, 4000, n[0].Ip, n[0].Port, again, again.Length);
                World.Run(250);
                if (n[0].Players == 3) there = true;
                if (there && n[0].Players == 2) gone = true;
            }
            Check(there && gone, "repeating the Join holds a place for 8 s at most");
            // a program that keeps the connection but is not the game
            Node c = new Node("c2");
            Talk quiet = new Talk();
            quiet.Quiet = true;
            c.Game = quiet.Frame;
            c.QuickMatch();
            Check(World.RunUntil(delegate { return c.State == Node.Client; }, 8000), "c joins");
            World.Run(55000);
            Check(c.State == Node.Client, "55 s without a game message are allowed");
            World.Run(8000);
            Check(c.State == Node.Ended && n[0].Players == 2, "after a minute the place is free again");
        }
    }
}
