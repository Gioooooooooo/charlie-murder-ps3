// What the players of Charlie Murder may send each other. The game believes every message, so this
// checker stands between the network and the game: NetworkSession gives it each packet of game data
// that arrives, and it returns the packet without the messages that are not allowed. The host checks
// everything, also what it only passes on, and removes a player who goes on breaking the rules. A client
// checks what reaches it and leaves a host that breaks them.
//
// A packet is one byte of state, then messages (a byte that names the kind, then its fields) up to
// message 1. No message has a length, so a kind that is not known here makes the rest unreadable.
//
// Four outcomes for a message that is not plainly right:
//   Watch     it is let through and logged: the rule may not hold for every honest player
//   Odd       removed; the game itself would misread it, also from an honest player
//   Damaged   removed; counts a little
//   Cheating  removed; the unmodified game cannot send it
using System;
using System.Collections.Generic;
using System.IO;
using Cil2C.Runtime;

namespace Microsoft.Xna.Framework.Net
{
    internal sealed class NetRules
    {
        internal static bool Enabled = true;      // false in the tests that send no game messages
        /// <summary>Everything is checked and logged, but nothing is removed and nobody has to leave.
        /// To be turned off once real games have shown that the rules fit every honest player.</summary>
        internal static bool WatchOnly = true;
        internal static string Folder = "";       // in front of the game's own file names

        private const int Odd = 1, Damaged = 2, Cheating = 3;
        // a player's score: each bad packet adds to it, each second takes one away
        private const int DamagedCosts = 1, CheatingCosts = 4, Limit = 80;
        private const long GameDataWithin = 60 * NetTransport.Second;

        // Honest: 20 packets a second to each of 3 players. One that was loading gets up to 30 s at once.
        private const int PacketsPerSecond = 240, PacketsAtOnce = 4000;
        private const int BytesPerSecond = 1 << 20, BytesAtOnce = 16 << 20, MaxPacket = 64 * 1024, LargePacketOfClient = 16 * 1024;

        // the sizes of the game's tables
        private const int Characters = 16, Players = 4, Weapons = 85, FirstBodyPart = 2048, BodyParts = 32, FirstSmashable = 2176, Smashables = 128;
        private const int SmashKinds = 77, ClothesKinds = 164, ParticleKinds = 150, LootPlaces = 64, MiscItems = 22, Relics = 100, Buffs = 21, Modes = 91;
        private const int Levels = 100, PlayableCharacters = 5, Bands = 4, Playthroughs = 3, MapNodes = 1024;
        private const int NewFlags = 128, MapFlags = 1000;      // new global flags in a session; flags of one level
        private static readonly byte[] animations = { 198, 185, 182, 177, 190 };

        // who sends a kind of message
        private const byte Nobody = 0, Anyone = 1, HostOnly = 2, ToHost = 3;
        private const int Kinds = 51;
        private static readonly byte[] sender =
        {
            /*  0 */ Anyone, Anyone, Anyone, Anyone, HostOnly, Anyone, Anyone, Anyone, Nobody, HostOnly,
            /* 10 */ HostOnly, ToHost, HostOnly, HostOnly, HostOnly, HostOnly, ToHost, HostOnly, ToHost, ToHost,
            /* 20 */ Anyone, HostOnly, Anyone, Anyone, ToHost, HostOnly, HostOnly, HostOnly, Anyone, HostOnly,
            /* 30 */ HostOnly, HostOnly, ToHost, HostOnly, HostOnly, HostOnly, HostOnly, Anyone, HostOnly, HostOnly,
            /* 40 */ HostOnly, HostOnly, Anyone, Anyone, HostOnly, HostOnly, Nobody, HostOnly, HostOnly, Anyone,
            /* 50 */ HostOnly
        };

        /// <summary>What is known of one player.</summary>
        private sealed class Player
        {
            internal int Slot = -1;          // the character that is his
            internal bool SlotUsed;          // he has sent something for it, so he knows
            internal int Character;          // Charlie, Lester, Tommy, Rex, Kelly
            internal long Filled;            // when the two allowances were last topped up
            internal double Packets = PacketsAtOnce, Bytes = BytesAtOnce;
            internal bool Placed;
            internal int X, Y;
            internal int Level = -1;
            internal float Cash = float.NaN;
            internal long WindowStart, WatchLogged;
            internal readonly int[] Window = new int[Kinds];      // messages of each kind in the last 10 s
            internal int Watches;
        }

        private readonly bool host;
        private readonly Player[] players = new Player[256];      // by gamer id
        private readonly int[] score = new int[256];              // by machine id
        private readonly long[] scoreTime = new long[256], joined = new long[256];
        private readonly bool[] talked = new bool[256];
        private readonly int[] slots = { -1, -1, -1, -1 };        // the gamer id of each of the four characters
        private readonly bool[] modes = new bool[Modes];          // the special modes the host has been in
        private readonly Dictionary<string, bool> flags = new Dictionary<string, bool>();
        private readonly bool[] unknownLogged = new bool[256];
        private int mapFlags, games, lines, ownErrors;

        // the packet being read
        private byte[] data;
        private int at;
        private bool overrun;          // a field lies behind the end of the packet
        private bool unreadable;       // the length of this message is not known
        private int verdict;
        private string reason;
        private Player me;
        private string name;
        private bool fromHost, own;
        private readonly int[] count = new int[Kinds];
        private int slotsAt = -1;      // where message 47 begins; used once it is allowed

        internal NetRules(bool host) { this.host = host; if (Enabled) LoadClothes(); }

        // ids are used again after 255 visits
        internal void NewPlayer(byte gamer) { players[gamer] = null; }
        internal void NewMachine(byte machine, long now)
        {
            score[machine] = 0;
            talked[machine] = wouldRemove[machine] = false;
            joined[machine] = now;
        }

        // ---- the outside

        /// <summary>The payload as the game may see it: the same array, a shorter copy, or null.</summary>
        internal byte[] Check(NetworkGamer from, bool toHost, byte[] payload, long now)
        {
            if (!Enabled) return payload;
            Begin(from, now);
            own = false;
            if (!Allowance(payload.Length, now)) { Punish(from.Machine.Id, DamagedCosts, "sends too much", now); return WatchOnly ? payload : null; }
            byte[] result = Read(payload, toHost, from.Machine.Id, now);
            if (result != null) talked[from.Machine.Id] = true;
            return WatchOnly ? payload : result;
        }

        /// <summary>
        /// What this machine's own game sends is read too. It tells the host whose character is whose. And it
        /// tests the rules: a complaint about an unmodified game's own message is an error in this file.
        /// </summary>
        internal void Sent(NetworkGamer from, bool toHost, byte[] payload, long now)
        {
            if (!Enabled) return;
            Begin(from, now);
            own = true;
            Read(payload, toHost, from.Machine.Id, now);
            own = false;
        }

        /// <summary>The player has broken the rules often enough.</summary>
        internal bool Guilty(byte machine) { return !WatchOnly && score[machine] >= Limit; }

        /// <summary>A machine that keeps its connection alive but whose game has never said anything.</summary>
        internal bool NeverPlayed(byte machine, long now)
        {
            if (!Enabled || talked[machine] || now - joined[machine] <= GameDataWithin) return false;
            if (WatchOnly) WouldRemove(machine, "it does not play");
            return !WatchOnly;
        }
        private readonly bool[] wouldRemove = new bool[256];
        private void WouldRemove(byte machine, string why)
        {
            if (wouldRemove[machine]) return;
            wouldRemove[machine] = true;
            Native.Log("net: rules: WOULD REMOVE machine " + machine.ToString() + ": " + why);
        }

        internal void Punish(byte machine, int cost, string what, long now)
        {
            if (!Enabled) return;
            long seconds = (now - scoreTime[machine]) / NetTransport.Second;
            if (seconds > 0)
            {
                score[machine] = (int)Math.Max(0, score[machine] - seconds);
                scoreTime[machine] = score[machine] == 0 ? now : scoreTime[machine] + seconds * NetTransport.Second;
            }
            score[machine] += cost;
            if (WatchOnly && score[machine] >= Limit) WouldRemove(machine, what);
            Log("machine " + machine.ToString() + (cost == CheatingCosts ? " CHEATING: " : " dropped: ") + what + " (score " + score[machine].ToString() + " of " + Limit.ToString() + ")");
        }
        internal void PretendsToBeAnother(byte machine, long now) { Punish(machine, CheatingCosts, "speaks for another player", now); }

        // a flood of bad messages must not become a flood of log lines
        private void Log(string what)
        {
            if (++lines <= 200) Native.Log("net: rules: " + what);
            else if (lines == 201) Native.Log("net: rules: no more lines in this session");
        }

        // ---- one packet

        private void Begin(NetworkGamer from, long now)
        {
            me = players[from.Id];
            if (me == null)
            {
                me = players[from.Id] = new Player();
                me.Filled = me.WindowStart = now;
                for (int i = 0; i < Players; i++) if (slots[i] == from.Id) me.Slot = i;
            }
            name = from.Gamertag;
            fromHost = from.IsHost;
            if (now - me.WindowStart > 10 * NetTransport.Second)
            {
                me.WindowStart = now;
                Array.Clear(me.Window, 0, Kinds);
            }
        }

        private bool Allowance(int length, long now)
        {
            double seconds = (double)(now - me.Filled) / NetTransport.Second;
            me.Filled = now;
            me.Packets = Math.Min(PacketsAtOnce, me.Packets + seconds * PacketsPerSecond);
            me.Bytes = Math.Min(BytesAtOnce, me.Bytes + seconds * BytesPerSecond);
            if (me.Packets < 1 || me.Bytes < length || length > MaxPacket) return false;
            me.Packets -= 1;
            me.Bytes -= length;
            return true;
        }

        private byte[] Read(byte[] payload, bool toHost, byte machine, long now)
        {
            data = payload;
            at = 0;
            overrun = unreadable = false;
            Array.Clear(count, 0, Kinds);
            if (!fromHost && payload.Length > LargePacketOfClient) Watch("a packet of " + payload.Length.ToString() + " bytes", now);
            U8();                      // pause, friendly fire
            if (overrun) { Report(machine, Damaged, "an empty packet", now); return null; }
            byte[] kept = null;        // what is left, once something has been removed
            int length = 0, copied = 0;
            while (true)
            {
                int start = at;
                int kind = U8();
                if (!overrun && kind == 1) break;
                if (!overrun && kind == 255) continue;      // follows message 14; the game skips it
                verdict = 0;
                reason = "";
                slotsAt = -1;
                if (overrun) reason = "no end";
                else if (kind < Kinds) Message(kind, toHost, now);
                else
                {
                    unreadable = true;
                    if (!unknownLogged[kind]) { unknownLogged[kind] = true; Log((own ? "OWN message" : "message of " + name) + " of the unknown kind " + kind.ToString() + ", dropped with the rest of its packet"); }
                }
                if (overrun || unreadable)
                {
                    // nothing after this can be read: the packet ends here
                    if (overrun) Bad(Damaged, reason.Length > 0 ? reason : "cut off");
                    if (verdict != 0) Report(machine, verdict, "message " + kind.ToString() + ": " + reason, now);
                    if (kept == null) kept = new byte[payload.Length + 1];
                    Array.Copy(payload, copied, kept, length, start - copied);
                    length += start - copied;
                    kept[length++] = 1;
                    return Cut(kept, length);
                }
                if (verdict != 0)
                {
                    Report(machine, verdict, "message " + kind.ToString() + ": " + reason, now);
                    if (kept == null) kept = new byte[payload.Length + 1];
                    Array.Copy(payload, copied, kept, length, start - copied);
                    length += start - copied;
                    copied = at;
                }
                else if (slotsAt >= 0) LearnSlots(slotsAt);
            }
            if (kept == null) return payload;
            Array.Copy(payload, copied, kept, length, at - copied);
            return Cut(kept, length + at - copied);
        }
        private static byte[] Cut(byte[] d, int length)
        {
            byte[] r = new byte[length];
            Array.Copy(d, r, length);
            return r;
        }

        private void Report(byte machine, int what, string text, long now)
        {
            if (own)
            {
                if (what == Odd) return;
                if (++ownErrors <= 20) Log("OWN " + text + " - please report this line");
                return;
            }
            text = name + ": " + text;
            if (what == Odd) { if (MayLog(now)) Log("removed, no fault of the player: " + text); return; }
            Punish(machine, what == Cheating ? CheatingCosts : DamagedCosts, text, now);
        }

        private bool MayLog(long now)
        {
            if (me.Watches >= 40 || (me.Watches > 5 && now - me.WatchLogged < 10 * NetTransport.Second)) return false;
            me.Watches++;
            me.WatchLogged = now;
            return true;
        }

        private void Watch(string what, long now) { if (!overrun && MayLog(now)) Log((own ? "OWN watch: " : "watch: " + name + ": ") + what); }

        private void Bad(int how, string what)
        {
            if (how <= verdict) return;
            verdict = how;
            reason = what;
        }
        private void Range(int value, int low, int high, string what)
        {
            if (!overrun && (value < low || value > high)) Bad(Cheating, what + " " + value.ToString());
        }

        [RuntimeImport("cil_f32_from_bits")] private static extern float FromBits(int bits);

        // ---- the fields, as the game's NetPacker and BinaryReader read them

        private int U8()
        {
            if (at >= data.Length) { overrun = true; return 0; }
            return data[at++];
        }
        private int S8() { return (sbyte)U8(); }
        private bool Flag() { return U8() != 0; }
        private void Skip(int n) { if (n > data.Length - at) { overrun = true; at = data.Length; } else at += n; }
        private int I16() { int a = U8(); return (short)(a | (U8() << 8)); }
        private int I32() { int a = U8(), b = U8(), c = U8(); return a | (b << 8) | (c << 16) | (U8() << 24); }
        private float F32() { return FromBits(I32()); }

        private const int Text = 0, Map = 1, GameFlag = 2;
        /// <summary>A string; null when it is longer than the game's or has other characters.</summary>
        private string Str(int most, int of, string what)
        {
            int n = 0, shift = 0, b;
            do { b = U8(); n |= (b & 127) << shift; shift += 7; } while (b >= 128 && shift < 35);
            if (n < 0 || n > data.Length - at) { overrun = true; return null; }
            int start = at;
            at += n;
            if (n > most) { Bad(Cheating, what + " of " + n.ToString() + " characters"); return null; }
            if (of == Text)
            {
                for (int i = start; i < at; i++) if (data[i] < 32) { Bad(Cheating, what + " with a control character"); return null; }
                return "";
            }
            char[] c = new char[n];
            for (int i = 0; i < n; i++) c[i] = (char)data[start + i];
            string s = new string(c);
            if (of == Map && s == "*exittoworldmap*") return s;
            for (int i = 0; i < n; i++)
            {
                char x = c[i];
                if ((x >= 'a' && x <= 'z') || (x >= '0' && x <= '9') || (x >= 'A' && x <= 'Z') || x == '_' || (of == GameFlag && x == '-')) continue;
                Bad(Cheating, what + " with the character " + ((int)x).ToString());
                return null;
            }
            return s;
        }

        // ---- the messages

        private void Message(int kind, bool toHost, long now)
        {
            byte who = sender[kind];
            if (who == Nobody) { Bad(Cheating, "the game never sends it"); unreadable = true; return; }
            if (who == HostOnly && !fromHost)
            {
                // The game forgets to clear these when its own session ends: an honest player who was the
                // host of an earlier one may send them, some in every packet.
                bool left = kind == 21 || kind == 29 || kind == 30 || kind == 36 || kind == 39;
                Bad(left ? Odd : Cheating, "only the host sends it");
            }
            if (who == ToHost && (fromHost || !toHost)) Bad(Cheating, "only for the host");
            int most = kind == 45 ? 32 : kind == 27 ? Smashables : kind == 17 ? LootPlaces : kind == 32 ? 256 : 1;
            if (++count[kind] > most) Bad(Cheating, "too often in one packet");
            me.Window[kind]++;
            switch (kind)
            {
                case 0: PlayerUpdate(); break;
                case 2: Clothes(); break;
                case 3: Character(false, now); break;
                case 4: S8(); Watch("a level change of the game's test menu", now); break;
                case 5: Stats(now); break;
                case 6: Status(now); break;
                case 7:
                {
                    int on = 0;
                    for (int i = 0; i < 13; i++)
                    {
                        int b = U8();
                        for (int bit = 0; bit < 8 && i * 8 + bit < Relics; bit++) if ((b & (1 << bit)) != 0) on++;
                    }
                    Skip(on);
                    break;
                }
                case 9: Range(U8(), 0, Modes - 1, "mode"); break;
                case 10:
                {
                    int mode = S8();
                    Range(mode, -1, Modes - 1, "mode");
                    if (mode >= 0 && mode < Modes) { HostMode(mode); if (own || !host) modes[mode] = true; }
                    S8();      // the music track
                    break;
                }
                case 11:
                {
                    int mode = S8();
                    Range(mode, 0, Modes - 1, "mode");
                    ClientMode(mode);
                    // an old one may still be on its way, but one the host was never in?
                    if (host && !own && ownErrors == 0 && mode >= 0 && mode < Modes && !modes[mode]) Bad(Odd, "a mode that the game was never in: " + mode.ToString());
                    break;
                }
                case 12: Monsters(now); break;
                case 13:
                    U8();
                    Level("level", now);
                    U8();
                    if (verdict == 0) mapFlags = 0;
                    break;
                case 14:
                    Level("level", now);
                    Level("level to the left", now);
                    U8();
                    U8();
                    for (int i = 0; i < Smashables && !overrun; i++)
                    {
                        int def = I16();
                        if (def <= -1) continue;
                        Range(def, 0, SmashKinds - 1, "object kind");
                        Skip(6);
                    }
                    if (verdict == 0) mapFlags = 0;
                    break;
                case 15:
                {
                    int n = U8();
                    Range(n, 0, LootPlaces, "number of items");
                    for (int i = 0; i < n && !overrun; i++) { Range(U8(), 0, LootPlaces - 1, "item place"); Loot(now); }
                    break;
                }
                case 16: Range(U8(), 0, LootPlaces - 1, "item place"); break;
                case 17: Range(U8(), 0, Players - 1, "character"); Loot(now); break;
                case 18: Loot(now); Often(18, 60, "items dropped", now); break;
                case 19:
                {
                    string map = Str(32, Map, "level");
                    if (map == null) break;
                    if (map.Length == 0 || map[0] == '*') Bad(Damaged, "no level");
                    else if (clothesLayers != null && !File.Exists(Folder + "map/data/" + map + ".zax")) Bad(Damaged, "no such level: " + map);
                    Often(19, 3, "doors opened", now);
                    break;
                }
                case 20:
                {
                    // the original game goes on sending this one from a client for ever: no limit
                    int owner = U8();
                    Range(owner, 0, Players - 1, "character");
                    if (!fromHost && me.Slot >= 0 && owner != me.Slot) Watch("leaves for the map as character " + owner.ToString(), now);
                    break;
                }
                case 21: if (Level("level", now) == "") Bad(Odd, "no level"); if (verdict == 0) mapFlags = 0; break;
                case 22:
                    Mine(U8());
                    Skip(6);
                    Range(I16(), 0, MapNodes - 1, "place on the map");
                    Range(I16(), -1, MapNodes - 1, "place on the map");
                    break;
                case 23:
                    Range(U8(), 0, Players - 1, "character");
                    Often(23, 10, "players revived", now);
                    break;
                case 24:
                {
                    int other = U8();
                    Range(other, 0, Players - 1, "character");
                    if (other == me.Slot) Watch("teams up with himself", now);
                    Often(24, 10, "teams", now);
                    break;
                }
                case 25: Range(U8(), 0, Players - 1, "character"); Range(U8(), 0, Players - 1, "character"); break;
                case 26: Script(); break;
                case 27: Range(U8(), 0, Smashables - 1, "object"); Smashable(); break;
                case 28: Triggers(now); break;
                case 29:
                {
                    int n = U8();
                    Range(n, 0, 250, "number of weapons");
                    for (int i = 0; i < n && !overrun; i++) { Range(I16(), 0, Weapons - 1, "weapon"); Skip(12); Range(S8(), -1, Characters - 1, "owner"); Skip(5); }
                    break;
                }
                case 30:
                {
                    int n = U8();
                    Range(n, 0, BodyParts, "number of body parts");
                    for (int i = 0; i < n && !overrun; i++)
                    {
                        Skip(15);
                        Range(S8(), -1, Characters - 1, "owner");
                        Skip(2);
                        if ((U8() & 4) != 0) U8();
                    }
                    break;
                }
                case 31:
                {
                    int n = U8();
                    Range(n, 0, 4, "number of platforms");
                    Skip(7 * n);
                    break;
                }
                case 32:
                    Skip(6);
                    Range(U8(), 0, SmashKinds - 1, "object kind");
                    Often(32, 400, "objects placed", now);
                    break;
                case 33:
                {
                    int last = U8();
                    Range(last, 0, Smashables - 1, "number of objects");
                    for (int i = 0; i <= last && i < Smashables && !overrun; i++) Smashable();
                    break;
                }
                case 34: U8(); if (!own && verdict == 0 && ++games > 1) Watch("new game number " + games.ToString() + " in this session", now); break;
                case 35: Range(U8(), 0, Playthroughs - 1, "playthrough"); break;
                case 36:
                {
                    int n = U8();
                    Range(n, 0, 128, "number of particles");
                    for (int i = 0; i < n && !overrun; i++) { Range(U8(), 0, ParticleKinds - 1, "particle"); Skip(16); }
                    break;
                }
                case 37:
                {
                    float cash = F32();
                    if (overrun) break;
                    if (!Finite(cash)) { Bad(Cheating, "money that is no number"); break; }
                    if (cash < 0 || cash > 1000000f) Watch("has " + ((long)cash).ToString() + " dollars", now);
                    else if (cash - me.Cash > 20000f) Watch("got " + ((long)(cash - me.Cash)).ToString() + " dollars at once", now);
                    me.Cash = cash;
                    break;
                }
                case 38: { int owner = S8(); if (owner < -1 || owner >= Players) Watch("menu owner " + owner.ToString(), now); break; }
                case 39: { int owner = U8(); if (owner >= Players && owner != 255) Bad(Odd, "menu owner " + owner.ToString()); break; }
                case 40: GlobalFlags(); break;
                case 41:
                {
                    int n = U8();
                    Range(n, 0, 4, "number of links");
                    Skip(4 * n);
                    break;
                }
                case 42: I16(); break;
                case 43: case 44: case 49: break;
                case 45:
                {
                    int level = U8();
                    Range(level, 0, Levels - 1, "enemy level");
                    if (level > 40) Watch("experience for an enemy of level " + level.ToString(), now);
                    Often(45, 100, "enemies defeated", now);
                    break;
                }
                case 47: GamerMap(); break;
                case 48: Str(64, Text, "enemy name"); break;
                case 50: Range(U8(), 0, Modes - 1, "mode"); break;
            }
        }

        private static bool Finite(float f) { return f - f == 0f; }

        private void Often(int kind, int most, string what, long now)
        {
            if (!own && me.Window[kind] == most + 1) Watch("more than " + most.ToString() + " " + what + " in 10 s", now);
        }

        /// <summary>A message for one character: his own.</summary>
        private void Mine(int character)
        {
            if (overrun) return;
            if (character == me.Slot) { me.SlotUsed = true; return; }
            if (character >= Characters) { Bad(Cheating, "character " + character.ToString()); return; }
            // A machine that has just joined still has to learn which one is his. Its first packet may also
            // hold actions of an earlier session, in which it was the host and acted for the enemies.
            if (me.Slot < 0 && character < Players && slots[character] < 0) return;
            Bad(me.SlotUsed ? Cheating : Odd, "character " + character.ToString() + ", his is " + me.Slot.ToString());
        }

        private string Level(string what, long now)
        {
            string map = Str(32, Map, what);
            if (map != null && map.Length > 0 && map[0] != '*' && map != "trialendmap" && clothesLayers != null && !own && !File.Exists(Folder + "map/data/" + map + ".zax"))
                Watch("no such level: " + map, now);
            return map;
        }

        private void PlayerUpdate()
        {
            U8();
            int character = U8(), band = U8();
            Range(character, 0, PlayableCharacters - 1, "kind of character");
            Range(band, 0, Bands - 1, "band");
            if (!overrun && verdict == 0) me.Character = character;
        }

        private void Weapon(bool second)
        {
            int w = I16();
            Skip(second ? 2 : 3);
            if (!overrun && !IsWeapon(w)) Bad(Cheating, "weapon " + w.ToString());
        }
        private static bool IsWeapon(int w)
        {
            return w >= 0 && (w < Weapons || (w >= FirstBodyPart && w < FirstBodyPart + BodyParts) || (w >= FirstSmashable && w < FirstSmashable + Smashables));
        }

        /// <summary>
        /// How many bytes the game writes after the rest for some animations of the players' characters:
        /// two for eating, drinking and buying, one for reviving. Only the animation's number is sent.
        /// </summary>
        private static int Tail(int character, int animation)
        {
            switch (character)
            {
                case 0: return animation == 56 || animation == 59 || animation == 171 || animation == 172 ? 2 : animation == 80 ? 1 : 0;
                case 1: return animation == 55 || animation == 56 || animation == 167 ? 2 : animation == 87 ? 1 : 0;
                case 2: return animation == 56 || animation == 57 || animation == 164 ? 2 : animation == 88 ? 1 : 0;
                case 3: return animation == 56 || animation == 57 || animation == 160 ? 2 : animation == 88 ? 1 : 0;
                case 4: return animation == 56 || animation == 59 || animation == 172 ? 2 : animation == 80 ? 1 : 0;
            }
            return 0;
        }

        private void Character(bool monster, long now)
        {
            int x = I16(), y = I16();
            Skip(8);
            float hp = F32();
            U8();
            int b = U8(), c = U8();
            if (overrun) return;
            if (!monster)
            {
                me.X = x;
                me.Y = y;
                me.Placed = true;
                if (!Finite(hp) || hp > 20000f) Watch("health " + (Finite(hp) ? ((long)hp).ToString() : "that is no number"), now);
            }
            // the fields of a computer player; with them the game would read the rest differently
            if (((b & 4) != 0) == !monster) { Bad(Cheating, monster ? "an enemy without its orders" : "orders for a computer player"); }
            if ((c & 128) != 0) U8();
            if ((b & 1) != 0) Range(S8(), 0, Characters - 1, "grabs character");
            if ((b & 2) != 0) Range(S8(), 0, Characters - 1, "grabbed by character");
            if ((c & 4) != 0) Weapon(false);
            if ((c & 8) != 0) Weapon(true);
            if ((c & 16) != 0) Skip(2);
            if ((c & 32) != 0) U8();
            if ((b & 4) != 0)
            {
                U8();
                int job = S8();
                Skip(5);
                if (job == 29) Skip(8);
            }
            int animation = U8();
            Skip(2);
            if ((b & 4) != 0) return;
            if (!overrun && animation >= animations[me.Character]) Bad(Damaged, "animation " + animation.ToString());
            U8();
            if ((b & 8) != 0) { Range(U8(), 0, Characters - 1, "finishes off character"); Skip(7); }
            if ((b & 16) != 0) { Range(S8(), 0, 5, "spell place"); Range(S8(), -1, 8, "spell"); }
            if ((b & 64) != 0) U8();
            int tail = Tail(me.Character, animation);
            if (tail == 2) Skip(2);
            if (tail == 1) Range(S8(), -1, Characters - 1, "revives character");
        }

        private void Monsters(long now)
        {
            int n = U8();
            Range(n, 0, Characters - Players, "number of enemies");
            for (int i = 0; i < n && !overrun; i++)
            {
                Range(U8(), Players, Characters - 1, "enemy");
                Range(I16(), 0, short.MaxValue, "kind of enemy");
                int b = U8();
                for (int bit = 4; bit < 7; bit++) if ((b & (1 << bit)) != 0) { Range(U8(), 0, Buffs - 1, "effect"); Skip(5); }
                Character(true, now);
            }
        }

        private void Clothes()
        {
            Skip(2);
            for (int i = 0; i < 4 && !overrun; i++)
            {
                int kind = U8();
                if (kind == 255) continue;
                Range(kind, 0, ClothesKinds - 1, "clothes");
                U8();
                int layers = U8();
                // with another number the game stops here and takes the rest for new messages
                if (clothesLayers != null && kind < clothesLayers.Length && layers != clothesLayers[kind]) Bad(Odd, "clothes " + kind.ToString() + " with " + layers.ToString() + " layers");
                Skip(4 * layers);
                Str(64, Text, "clothes name");
                Skip(8 + 2 + 4 * 3 + 4);
            }
        }

        private void Stats(long now)
        {
            for (int i = 0; i < 6; i++)
            {
                int stat = I16();
                if (!overrun && (stat < 0 || stat > 500)) Watch("a skill of " + stat.ToString(), now);
            }
            U8();
            for (int i = 0; i < 4 + 9; i++)
            {
                int spell = S8();
                if (i < 4) Range(spell, -1, 8, "spell");
                else if (!overrun && (spell < -1 || spell > 8)) Watch("spell " + spell.ToString(), now);
            }
            int level = I16();
            Range(level, 0, Levels, "player level");
            if (overrun || verdict != 0) return;
            if (level > 51) Watch("level " + level.ToString(), now);
            else if (me.Level >= 1 && level > me.Level + 3) Watch("from level " + me.Level.ToString() + " to " + level.ToString() + " at once", now);
            me.Level = level;
        }

        private void Status(long now)
        {
            int b = U8() & 31;
            if ((b & 1) != 0) Skip(2);
            if ((b & 2) != 0)
            {
                Range(U8(), 0, Levels, "player level");
                Skip(5);
            }
            // the game opens one and closes the others, and would then read less than was written
            if ((b & (b - 1)) != 0) Bad(Odd, "two menus open at once");
        }

        private void Loot(long now)
        {
            Skip(12);
            int kind = U8();
            Range(kind, 0, 4, "kind of item");
            if (kind == 1)
            {
                Skip(5);
                int layers = I32();
                Range(layers, 0, 16, "number of layers");
                for (int i = 0; i < layers && !overrun; i++) { Str(64, Text, "layer name"); Skip(48); }
                Str(64, Text, "clothes name");
                Skip(8);
                Str(64, Text, "clothes name");
                for (int i = 0; i < 14; i++)
                {
                    int value = I32();
                    if (!overrun && (value < -1 || value > 10000)) Watch("clothes with a value of " + value.ToString(), now);
                }
                Skip(4);
            }
            else if (kind == 2)
            {
                Str(64, Text, "food name");
                Skip(32);
                Str(256, Text, "food description");
                Skip(16);
            }
            else if (kind == 3) Range(I32(), 0, Relics - 1, "relic");
            else if (kind == 4) { Range(I32(), 0, MiscItems - 1, "item"); Skip(4); }
        }

        private void Smashable()
        {
            if (!Flag()) return;
            Skip(6);
            Range(I16(), 0, SmashKinds - 1, "object kind");
            Range(I16(), -1, Characters - 1, "carried by character");
            Skip(6);
        }

        private void Triggers(long now)
        {
            int n = U8();
            Range(n, 0, 128, "number of actions");
            for (int i = 0; i < n && !overrun; i++)
            {
                int x = I16(), y = I16();
                Skip(4);
                I16();
                int id = U8(), what = U8();
                if (fromHost) Range(id, 0, Characters - 1, "character");
                else
                {
                    Mine(id);
                    if (me.Placed && !overrun && (Math.Abs(x - me.X) > 3000 || Math.Abs(y - me.Y) > 3000)) Watch("acts " + Math.Abs(x - me.X).ToString() + ", " + Math.Abs(y - me.Y).ToString() + " away from his character", now);
                }
                Range(what, 0, 1, "kind of action");
                if (what != 1) continue;
                int w = I16();
                Skip(3);
                if (!overrun && w != -1 && !IsWeapon(w)) Bad(Cheating, "weapon " + w.ToString());
            }
        }

        private void Script()
        {
            int n = U8();
            for (int i = 0; i < n && !overrun; i++) Str(64, Text, "level flag");
            // the game keeps them until the level changes
            if (own) n = 0;
            mapFlags += n;
            if (mapFlags > MapFlags) Bad(Cheating, "more than " + MapFlags.ToString() + " level flags");
            Skip(3);
            Skip(U8());
        }

        /// <summary>These are saved with the player's game, and nothing ever removes them.</summary>
        private void GlobalFlags()
        {
            List<string> added = null;
            while (!overrun)
            {
                string s = Str(32, GameFlag, "flag");
                if (s == null) continue;      // go on: the message has to be read to its end
                if (s.Length == 0) break;
                if (flags.ContainsKey(s)) continue;
                if (added == null) added = new List<string>();
                if (!added.Contains(s) && added.Count <= NewFlags) added.Add(s);
                if (flags.Count + added.Count > NewFlags) Bad(Cheating, "more than " + NewFlags.ToString() + " new flags");
            }
            if (added == null || overrun || verdict != 0) return;
            for (int i = 0; i < added.Count; i++) flags.Add(added[i], true);
        }

        private void GamerMap()
        {
            slotsAt = at;
            for (int i = 0; i < Players; i++)
            {
                if (!Flag()) continue;
                Skip(2);
                int character = U8(), band = U8();
                Range(character, 0, PlayableCharacters - 1, "kind of character");
                Range(band, 0, Bands - 1, "band");
            }
        }
        private void LearnSlots(int from)
        {
            int end = at;
            at = from;
            for (int i = 0; i < Players; i++)
            {
                slots[i] = -1;
                if (!Flag()) continue;
                slots[i] = U8();
                U8();
                int character = U8();
                U8();
                // a client's game takes the host's word for what the others play
                Player p = players[slots[i]];
                if (p != null && !host) p.Character = character;
            }
            at = end;
            for (int g = 0; g < players.Length; g++)
            {
                Player p = players[g];
                if (p == null) continue;
                int slot = -1;
                for (int i = 0; i < Players; i++) if (slots[i] == g) slot = i;
                if (slot != p.Slot) p.SlotUsed = false;
                p.Slot = slot;
            }
        }

        // ---- the special modes: each has its own fields, for the host (message 10) and for the clients (11)

        private void Base() { Skip(5); }
        private void Seats() { if (Flag()) Skip(16); }
        private void Aims()
        {
            for (int i = 0; i < Players; i++) if (Flag()) { Range(S8(), 0, Players - 1, "character"); Skip(5); }
        }

        private void HostMode(int mode)
        {
            switch (mode)
            {
                case 0: Base(); Skip(9); Seats(); break;                // highway
                case 6: Base(); Skip(19); Seats(); U8(); break;         // brooms
                case 7: Base(); Skip(13); Seats(); break;               // shopping carts
                case 8: Base(); Seats(); Skip(4); break;                // skate
                case 10: Skip(2); break;                                // boss introduction
                case 11:                                                // funleashed
                    Base();
                    Skip(2);
                    if (Flag())
                    {
                        while (!overrun)
                        {
                            int i = I16();
                            if (i == -1) break;
                            Range(i, 0, 511, "particle");
                            Skip(4);
                            Range(U8(), 0, Weapons - 1, "weapon");
                        }
                    }
                    Seats();
                    break;
                case 13: Base(); Skip(9); Seats(); U8(); break;         // birds
                case 14: case 87: Skip(5); Base(); break;
                case 15: case 16: case 49: U8(); Base(); break;
                case 25:                                                // sharks
                    Aims();
                    while (!overrun)
                    {
                        int i = S8();
                        if (i == -1) break;
                        Range(i, Players, Characters - 1, "enemy");
                        Skip(4);
                    }
                    Base();
                    break;
                case 26: Skip(16); Base(); break;
                case 27: Skip(8); Base(); break;
                case 43: U8(); break;
                case 50: Base(); Seats(); break;
                case 59: Skip(6 + 6 + 4 + 4 + 4 + 4 + 4 + 4); Base(); break;
                case 64: Skip(1 + 4 + 4 + 4 + 4); Base(); break;
                case 72: Seats(); Base(); break;                        // battle of the bands
                default: Base(); break;
            }
        }

        private void ClientMode(int mode)
        {
            switch (mode)
            {
                case 0: case 6: case 7: case 11: case 13: case 50: case 72: Seats(); break;
                case 8: Seats(); Skip(4); break;
                case 25: Aims(); break;
                case 27: Skip(8); break;
                case 62: for (int i = 0; i < Players; i++) if (Flag()) Skip(3); break;
                case 63: for (int i = 0; i < Players; i++) if (Flag()) Skip(2); break;
            }
        }

        // ---- from the game's own files

        /// <summary>How many layers each piece of clothing has; null while unknown: then it is not checked.</summary>
        private static byte[] clothesLayers;
        private static string clothesFrom;
        private static void LoadClothes()
        {
            string path = Folder + "clothes/master.zcm";
            if (clothesFrom == path) return;
            clothesFrom = path;
            clothesLayers = null;
            try
            {
                using (BinaryReader r = new BinaryReader(new MemoryStream(File.ReadAllBytes(path))))
                {
                    int n = r.ReadInt32();
                    if (n < 1 || n > 255) throw new IOException("unexpected contents");
                    byte[] l = new byte[n];
                    for (int i = 0; i < n; i++)
                    {
                        r.ReadInt32();
                        r.ReadBoolean();
                        int layers = r.ReadInt32();
                        if (layers < 0 || layers > 255) throw new IOException("unexpected contents");
                        l[i] = (byte)layers;
                        for (int k = 0; k < layers; k++) { r.ReadString(); r.ReadBytes(48); }
                        r.ReadString();
                        r.ReadInt32();
                        r.ReadInt32();
                    }
                    clothesLayers = l;
                }
            }
            catch (Exception e) { Native.Log("net: rules: clothes are not checked: " + e.Message); }
        }
    }

    /// <summary>
    /// Who a machine belongs to, for bans. Today that is its address. A CellLink account id, once the join
    /// handshake brings one that the host has verified, goes into Account here and in NetworkSession.Who;
    /// it then counts instead of the address.
    /// </summary>
    internal struct NetIdentity
    {
        internal uint Ip;
        internal ulong Token;        // of the visit
        internal string Account;     // null: unknown
        internal NetIdentity(uint ip, ulong token) { Ip = ip; Token = token; Account = null; }
        internal bool Same(NetIdentity other)
        {
            if (Account != null && other.Account != null) return Account == other.Account;
            return Ip == other.Ip || (Token != 0 && Token == other.Token);
        }
    }

    /// <summary>The machines the host has removed, for as long as its session lasts.</summary>
    internal sealed class NetBans
    {
        private const int Most = 256;
        private readonly List<NetIdentity> banned = new List<NetIdentity>();
        internal void Add(NetIdentity who)
        {
            if (Contains(who)) return;
            if (banned.Count == Most) banned.RemoveAt(0);
            banned.Add(who);
        }
        internal bool Contains(NetIdentity who)
        {
            for (int i = 0; i < banned.Count; i++) if (banned[i].Same(who)) return true;
            return false;
        }
    }
}
