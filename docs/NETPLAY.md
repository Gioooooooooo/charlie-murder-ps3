# LAN co-op

The game's own online menus work over the local network: **Xbox LIVE Match > Quick Match** joins an
open game on the LAN, or hosts one if there is none. No server or account is needed. On a console that CellLink
knows, Quick Match also asks the CellLink server, which picks an open game of anybody on it, also in another house
(see "Quick Match on CellLink's server" below).

`Microsoft.Xna.Framework.Net` is implemented in the XNA layer, so the game itself is unchanged:

| File | Contents |
| --- | --- |
| `xna/Xna/NetworkSession.cs` | Creating, finding and joining sessions; the player list; events |
| `xna/Xna/NetTransport.cs` | Packet format; reliable, ordered delivery; splitting of long messages |
| `xna/Xna/NetRelay.cs` | Play between different houses: the way through a relay |
| `xna/Xna/NetCrypto.cs` | Encryption: key exchange, keys of a connection, room key |
| `xna/Xna/NetCellLink.cs` | Joining by a ticket, the status file for CellLink, and Quick Match on CellLink's server |
| `xna/Xna/NetRules.cs` | Which game messages a player may send; scores and bans |
| `xna/Xna/Net.cs` | Players, `PacketReader`/`PacketWriter`, session properties |
| `xna/native/xna_net.c` | UDP sockets: Winsock on the PC, PSL1GHT's libnet on the PS3; the system's random numbers |
| `xna/native/xna_celllink.c` | The thread that reads and writes CellLink's files (status, tickets, searches) |
| `web/net_web.c` | Both of these for a browser: packets and texts go through shared memory to the website's own connection |
| `xna/native/xna_crypto.c`, `xna/native/monocypher/` | Monocypher 4.0.2, unmodified, and the calls into it |

## How it works

* UDP, the first free port of 3174 to 3177, so several copies can run on one PC. Searching is a
  broadcast to all four ports.
  On Windows the port is taken exclusively: RPCS3 binds to one address, and could otherwise share
  the port with a PC copy and receive its packets.
* Clients only talk to the host, which passes game data on to the other clients.
* Reliable messages are numbered, acknowledged and resent. Other messages are sent once, and one
  that arrives late is dropped.
* Loading a level blocks the game loop, so a silent player is only dropped after 30 seconds. Time in
  which a machine was itself loading does not count against the others.
* Two machines that search at the same moment agree on who hosts: one keeps searching a little longer.
* Packets start with `CMN3` and are encrypted: see below. Builds with the formats before it (`CMN1`,
  `CMN2`) cannot see newer ones.
* Before a new group of levels opens, the game's loader thread waits for the other players. Threads run
  inside `Thread.Start`, so while it waits, each question it asks (`RemoteGamers`) first runs one frame
  of the game: the network goes on and the game's own "Waiting" screen is drawn. The wait ends when
  everyone has reported, when the session is over, when a player has evidently been playing for 5
  seconds, or after the game's own limit of 20 seconds.
* The game does not check what other players send, so a damaged message can end in an exception that the
  game never catches. While others are (or just were) in the session, the XNA layer drops that message and
  goes on. The host removes a player who keeps sending such messages; if the game goes on failing without
  a message to blame, the session ends. Any other exception still ends the program.
* A machine that joins has to be heard within 3 seconds and to send game data within a minute, or its
  place is free again. At most 2 machines of one address can be waiting to be heard.
* A player who acknowledges nothing is dropped before the resend queue fills the memory.
* File names that contain a NUL or lead out of the title folder with `..` cannot be opened.
* A player's name is the first line of `player_name.txt` in the title folder (`USRDIR` on the PS3),
  up to 16 letters, digits, spaces or underscores. Equal names get a number.

Subscribing to `GamerJoined` calls the handler for every player already in the session, as in XNA.
The game depends on this.

## Encryption

| Packet | Readable on the network | Encrypted |
| --- | --- | --- |
| Find, Found | search number, session id, game mode (the session's properties), the host's public key | |
| Join, Accept | session id, a random token, a fresh public key | names, player list, state |
| Data, Leave | session id, token, packet number | everything else |
| Refuse, Cancel, Gone | session id, token, and 16 or 32 bytes that prove something | |

Find and Found no longer contain the host's name, the number of players or the sender's clock, so
`HostGamertag` is empty until one has joined; this game does not show it.

**Keys.** Found carries the session's X25519 public key S, Join a fresh one C, and Accept a fresh one H. That
is why the names in Join can be encrypted without another round trip. Two keys, one for each direction, come
from keyed BLAKE2b over both shared secrets (C with S, C with H), S, the whole Join, the clear part of Accept (which
contain C, H, the session id and the token) and the name `CMN3 data`; the hash's key is the room key. Every later
packet is sealed with XChaCha20-Poly1305. Its nonce is the packet's number, a 64-bit counter that is never used
twice; the clear part is authenticated with it. The receiver takes each number once, and nothing older than the
last 1024. A packet that fails changes nothing, not even the time of the last sign of life. The secrets are wiped
when the connection, the Join or the session ends.

**Room key.** 32 random bytes that both sides know (`NetCrypto.SetRoomKey`). It is all zero in an open LAN game.
With a room key, the host answers only searches that prove it, and a Join must prove it before the host does a
key exchange or reserves a place; otherwise the answer is a Refuse that looks like the one from a full session.
(Refuse is proven with the room key, too. Who has it stops at once, who does not cannot tell why and gives up after
6 seconds.) Nothing sets the room key yet; one friend at a time joins with a ticket instead (see below). It must be random, not a password, because who records a Join could try out short ones.

**Random numbers** come from the system only (`rand_s`, `sysGetRandomNumber`). If it has none, creating,
searching and joining fail as without a network, with a line in the log.

What this protects against, for anybody on the same network who is not in the session:

* Reading names or anything of the game. Recorded traffic stays unreadable later, too: the keys no longer exist.
  (The names in a Join depend on the session's key, which exists until the session ends.)
* Changing, repeating, reflecting or inventing packets, and removing a player. Leave is sealed like the rest. A
  Join never removes anybody, whatever address is on it: the host keeps the old connection until the program
  there answers it with Gone (see below) or it times out.
* Taking somebody's place with a copy of his Join. The copy and the original get the same Accept, which only the
  player can read, and genuine packets decide which address the host sends to. Copies of them that arrive before the
  originals can divert the host's answers, but only for as long as they do; the player's next packets bring them back.

What it does not:

* **Without a room key nobody knows who is at the other end.** Key exchange stops listening, not an impostor.
  Someone on the network can answer a search in the host's name while another player joins, with his own public key in Found, hold a session with each side, and then read and change everything. Anybody can
  also host a game or join one under any name. With a room key, only those who have it can do any of this. Nobody
  can get into a connection that was made before he came.
* A player in the session is trusted with what the session sends him. Encryption does not stop a changed game.
  The host reads and passes on everything.
* Addresses, the number, size and time of packets, and who plays with whom stay visible. Names are padded
  so that the size of Join says nothing and that of Accept little.
* Somebody who can block packets can always prevent or end a game. Joining can be disturbed: in an open game by a
  forged Refuse while the host is silent for more than 0.6 seconds or by a Join with a copied token, and in a room by repeating a Join that the host
  never got, which holds a place for 8 seconds. A flood uses up the
  8 Joins that a host looks at in a second (2 from one address), and in an open game strangers can take free places for 8 seconds.
* A copied search of a room can be repeated by a stranger to see that the room still exists.

A restarted program has lost its keys but must tell the other side that the old connection is gone. It says so with
Gone and a value that only it can make, from 32 random bytes in `net_install.bin` in the title folder; the other side
got the value, encrypted, during the join. Without the file the time limit of 30 seconds ends the old connection.
Who copies a title folder should leave it out: with the file one can end that player's connections.

**Cost.** 28 bytes a packet more than `CMN2` (largest packet: 1154 bytes, 1182 with IP and UDP). A host does three X25519
operations for each Join, and so does the client. Compiled for the PS3, one X25519 is 1.17 million instructions with
220,000 multiplications, so about 1 to 2 ms; a host does at most 2 Joins in a frame and 8 in a second, and Joins without
a valid proof, searches and malformed packets cost none. A packet of 300 bytes takes 13,000 instructions and one of 1100 bytes
34,000, some 5 to 20 microseconds. The times are estimates from the instruction counts, not measured on a PS3.

Monocypher is from github.com/LoupVaillant/Monocypher, tag 4.0.2, commit
`0d85f98c9d9b0227e42cf795cb527dff372b40a4`; `xna_crypto.c` has the SHA-256 of its files.

## Joining a friend with one press

CellLink, a server on a PC at home, and the game share two small text
files in the title folder. `docs/designs/game-files.md` in its repository describes them.

* **`celllink_status.txt`**: the game writes whether the player is in the menu, a lobby or a level, who is in
  the session, and on a host the port, the session's public key and an *invite secret*. It is written when
  something changes, at most once a second, and every 10 seconds. On a normal exit it says `closed`.
* **`celllink_join.txt`**: a ticket. The game looks for it at startup and every 2 seconds, deletes it, checks every
  line, and tells the game that an invitation was accepted. The game's own invitation code does the rest: it
  waits 2 seconds and then joins, but in a game, in character selection and on the world map it first asks whether
  to leave. Each ticket counts once.

If the session is over, full or already playing, or the other program is of another version, the player gets the
game's normal message that the join failed, at most 7 seconds after it began to join.

The **invite secret** is 32 random bytes, made new for each session and wiped with it. A Join may prove it instead of
the room key, and then everything that the room key does for the connection is done with the secret. Who has it may
also take a private slot. Who has not cannot, even if he knows the session id and its public key, and so a private
game (Custom Match) is now open to invited friends and to nobody else. Searches do not change: an open game is
still found by Quick Match, a private one never.

With a ticket the client **knows who the host is**: it uses the public key from the ticket, not one that it
hears on the network. Nobody without the secret half of that key can answer in the host's place. Without a
ticket (Quick Match) the gap described above remains.

The files have the protection of the disk they are on. Who can read the host's status file can join the game,
and who can write a ticket can make the game join a session of his choice. Two copies of the game need two title
folders, or they take each other's tickets.

The disk is read and written by a thread of its own, so that a slow hard disk never holds up a frame. The game only
copies at most 2 KB under a lock. (The PC build and the tests use the same thread; the timing on a PS3's hard disk has not been measured.)

A ticket can name a relay for friends in other houses, see below.

## Quick Match on CellLink's server

One CellLink server, everybody on it: Quick Match finds the open games of all of them, not only those on the own
network. CellLink's `docs/designs/quick-match.md` is the contract. The game only has Quick Match (no list of games),
so it always asks with `kind=quick`.

* `BeginFind` writes **`celllink_search.txt`** (`CELLLINK-SEARCH 1`, `id`, `kind=quick`, `max` = the players who join,
  `title=58410b83`) and goes on searching the network as before. It only does so if CellLink has written the console's
  identity (`/dev_hdd0/celllink/identity.txt`, looked for every 10 s; on the PC `<title folder>/../../../celllink/`):
  elsewhere nothing changes.
* CellLink reads the search at its next read of the status (every 5 s), deletes it and picks the best open game
  (`open=1` in the host's status: never a private or full one; same version; direct before relayed). It writes the normal
  join ticket and then **`celllink_found.txt`** with `result=joining` and the ticket's id, or `result=none`.
* While a search runs the thread looks for the answer and for tickets every 100 ms. A ticket that comes during a search
  is held, not turned into an invitation. The one that the answer names becomes a session in the search's result, with
  the ticket's key, invite secret and relay, and the game's own Quick Match joins it with `BeginJoin` (which enters the
  relay first). There is no invitation and no question. Other tickets that came meanwhile are invitations once the search
  is over; one that the answer named but that comes too late (4 s after the answer) joins nothing.
* The search waits for CellLink, because it picks among everybody, also among the sessions on this network: up to 7 s
  for the answer, 3 s after a search that got none, until CellLink answers again. A session heard on the network as well
  is joined directly (the game takes the shortest time; CellLink's has the `ping` of the answer, or 60 ms, 150 through a relay).
* `result=none`, `error` or `games`, no answer, or a ticket that cannot be used: the search ends with what the network
  gave, and with nothing the game hosts, as it always does. That game is then open, and CellLink sends the next player
  into it. A message in the answer is logged (`celllink: Quick Match: ...`); the game has no place to show it.
* An answer is read only if the whole file is right and its id is that of the search; the search file is deleted when
  the search ends, and one of a crashed run when the program starts.

A host's status says `open=1` while Quick Match may bring players: a public game with room, in the lobby (or later, if
it allows joining then). Who joins by Quick Match through CellLink proves the invite secret, like a ticket, so this
also works through the relay, where a host never answers a search.

## Through a relay

Players in different houses reach each other without opening a router port: each machine sends only to a
relay, which passes packets between the host and the other members of one room. The relay is part of
CellLink and not in this repository. `NetRelay.Use(value, session)` enters a room, with the value
`<IPv4>:<port>,<room, 32 hex digits>,<member key, 64 hex digits>` from a join ticket; the end of that session, or of the
attempt to join it, leaves it.

* Member N of the room has the address `240.0.0.N` here (the host is member 1). Sessions and encryption see an ordinary
  machine, and nobody learns another player's address. A packet that comes from such an address on the
  real network is dropped.
* A host does not answer searches that come through a relay: the answer holds the public key that a Join needs, and only a
  ticket may give that to somebody outside. A Join that comes through a relay must prove the invite secret.
* A host can enter a room at any time. Players in his own network stay connected directly.
* The relay answers a Hello with a fresh challenge, and a member who answers that from the same address
  with its key is bound to the address. After that every packet carries a number and a keyed BLAKE2b, with keys that
  are new for each binding. Packet formats: the top of `NetRelay.cs`.
* A machine that hears nothing for a second asks for a sign of life, and after 3 seconds it binds again. So a new address or
  a restarted relay costs 3 to 4 seconds. While a level loads nothing can be heard, and that time does not count.
* 30 bytes a packet more: the largest has 1184 bytes, 1212 with IP and UDP.
* Four players who send each other 20 messages of 200 bytes a second make 360 packets and 113 KB a second
  to the relay, and as much back (simulation; IP and UDP included).
* The relay sees addresses, sizes, times and the readable column of the table above, but cannot read or change the game.
  It can delay or drop packets.

## What players may send

**At present it only watches** (`NetRules.WatchOnly`): everything below is checked and logged, but nothing is taken
out, and `WOULD REMOVE machine N` is logged where a machine would have to leave. Only messages in another player's
name are always dropped. Removing starts once logs of real games show no complaint about honest players.

`NetRules` reads every packet of game data before the game does. The host checks what it receives and
what it passes on; a client checks what reaches it.

* Messages that only the host sends are accepted from the host only, and a player speaks for his own
  character only. Numbers that the game uses to look something up must exist; names and flags have a
  limited length and alphabet; a session can add at most 128 new flags to a saved game.
* A message that breaks a rule is taken out of its packet and the rest is delivered. If a message cannot
  be read, the packet ends there, because messages carry no length.
* Each bad packet adds to the machine's score (4 for what the unmodified game cannot send, 1 for a damaged
  packet or far too many of them), and each second takes 1 away. At 80 the host removes the machine and
  refuses its address for the rest of the session; a client leaves a host that gets there.
* What is only implausible (health, money, level or experience that jumps, actions far from the
  character, and the like) is logged and let through.
* The rules also read what the own game sends. A complaint there means that a rule is wrong.

| Log line | Meaning |
| --- | --- |
| `net: rules: OWN ...` | a rule does not fit the unmodified game: please report it |
| `net: rules: removed, no fault of the player: ...` | the game would have misread it; does not count |
| `net: rules: watch: <name>: ...` | implausible, let through |
| `net: rules: machine N dropped: ...` / `CHEATING: ...` | taken out, with the score so far |
| `net: rules: machine N REMOVED and banned for this session` | on the host |
| `net: rules: LEAVING, the host breaks the rules` | on a client |
| `net: rules: WOULD REMOVE machine N: ...` | only watching: here it would have been removed |

The checks run on each player's own machine, so a modified program can do to itself what it likes: each
machine decides about its own character's health, position, money and items. A ban goes by address until
there are accounts (`NetIdentity` is the place for an account id).

## Not done

* Play over the internet: the relay works in tests, but nobody has played through it yet. Tickets only reach
  consoles in the home network, and browsers through the website.
* Sending an invitation from inside the game ("Invite friends"): CellLink does that.
* A list of open games to choose from (`kind=list`, `kind=join`): the game's menu has no such screen. CellLink's
  website and XMB show the list.
* Adding a second local player to an online session is implemented but untested: the XNA layer signs
  in one profile.

## Automatic tests

`python tests/netplay/run_tests.py` compiles the session layer through cil2c and runs 2 to 4 simulated
machines in virtual time: lost, repeated, delayed and reordered packets, stalls of 25 s and more,
quitting, crashing, rejoining, simultaneous searches, hostile packets and attacks on the encryption. It runs the
real Monocypher, which it also checks against published test vectors. It needs no game files.
`RulesTests.cs` tests the rules with messages it writes itself: each kind from honest and dishonest
players, shortened and random packets, rates, and sessions with a cheating client or host.
`JoinTests.cs` writes tickets from a host's status file, as CellLink does, and `test_celllink.c` tests the
thread on the real disk. `--mutations` breaks the security checks of joining one by one and expects a test to fail each time.
`QuickMatchTests.cs` is CellLink for Quick Match: it reads the search, writes the ticket and the answer, in both orders,
late, damaged or not at all, and a guest in another house joins through the relay.
`RelayTests.cs` plays through a simulated relay: loss, delay and reordering, a relay that restarts or goes away, players whose
address changes, forged packets, and a host with players on both sides. With `--relay <path of relay.py>` four machines also
play through the real one on 127.0.0.1.
With `--asan` the same tests run under AddressSanitizer (give it its own `--work` folder).
`python tests/runtime/run_tests.py` does that for the C runtime with damaged strings, sizes and paths.

## Testing on one PC

Run two copies of the PC build with different title folders (`CIL2C_ROOT`) and, if wanted:

| Variable | Effect |
| --- | --- |
| `CM_PLAYER_NAME` | the player's name |
| `CM_NET_LOSS=15` | drop 15% of the packets sent |
| `CM_TRACE_THROWS=1` | print where every managed exception is thrown, also the ones the game ignores |
| `CM_NET_NO_BROADCAST=1` | searches reach nobody on the network, as between houses (for Quick Match through CellLink) |

| Check (2026-12-16) | Result |
| --- | --- |
| Two PC copies: join, pick characters, play the first scene and the level after it | works, both screens agree |
| The same with 15% packet loss in both directions | works |
| Host quits during a level | the other player gets the game's "session no longer available" message |
| Two copies of the PS3 build in RPCS3: join, pick characters, play the first scene, one leaves | works, 35 to 59 fps with both running |
| Four PC copies (`CMN2`): join, pick characters, play the first scene and into the street, three leave | works, all screens agree |
| Three PC copies (`CMN2`) with 15% packet loss, the same route | works |
| Going from one load group to another online (first street to second street), started by a test hook that calls the game's own transition | works between a PC and RPCS3, both ways round |
| Two PC copies, street to bar and back twice, started by the host and by the client, also with 15% packet loss (level changes requested by a test hook, not by walking to the door) | works, same map, players and enemies on both |
| The same with one machine 8 s slower to load, host or client | the other shows "Waiting", then both continue |
| The same with a 3 s hiccup of the client during the fade | works; the client waits about 5 s longer |
| The host quits while the client is still loading | no hang; the client plays on alone in the new level without a message (the game itself refuses to pause during a door transition) |
| World map to another area, then to the bar (hook) | works |
| PC build with the PS3 build in RPCS3 (little-endian with big-endian), each one hosting: join, pick characters, first fight, street | works, both screens agree; mostly 50 to 60 fps on the PC, 15 to 59 in RPCS3 beside it |
| The same with 15% of the PC's packets lost, with every character's position logged on both sides | works; no player or enemy was ever on one side only |
| Two real PS3s (one CFW, one PS3HEN) and the PS3 build in RPCS3: join, pick characters, first scene, street | works for the 4 minutes played; mostly 55 to 60 fps on the consoles, short dips to 23 while players joined |
