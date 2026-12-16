# LAN co-op

The game's own online menus work over the local network: **Xbox LIVE Match > Quick Match** joins an
open game on the LAN, or hosts one if there is none. No server or account is needed.

`Microsoft.Xna.Framework.Net` is implemented in the XNA layer, so the game itself is unchanged:

| File | Contents |
| --- | --- |
| `xna/Xna/NetworkSession.cs` | Creating, finding and joining sessions; the player list; events |
| `xna/Xna/NetTransport.cs` | Packet format; reliable, ordered delivery; splitting of long messages |
| `xna/Xna/NetCrypto.cs` | Encryption: key exchange, keys of a connection, room key |
| `xna/Xna/Net.cs` | Players, `PacketReader`/`PacketWriter`, session properties |
| `xna/native/xna_net.c` | UDP sockets: Winsock on the PC, PSL1GHT's libnet on the PS3; the system's random numbers |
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
6 seconds.) Nothing sets the room key yet: CellLink will. It must be random, not a password, because who records a Join could try out short ones.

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
  8 Joins that a host looks at in a second, and in an open game strangers can take free places for 8 seconds.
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

## Not done

* Invitations, and play over the internet. Private games (Custom Match) never answer a search, so
  without invitations nobody can join one yet.
* Adding a second local player to an online session is implemented but untested: the XNA layer signs
  in one profile.

## Automatic tests

`python tests/netplay/run_tests.py` compiles the session layer through cil2c and runs 2 to 4 simulated
machines in virtual time: lost, repeated, delayed and reordered packets, stalls of 25 s and more,
quitting, crashing, rejoining, simultaneous searches, hostile packets and attacks on the encryption. It runs the
real Monocypher, which it also checks against published test vectors. It needs no game files.
With `--asan` the same tests run under AddressSanitizer (give it its own `--work` folder).
`python tests/runtime/run_tests.py` does that for the C runtime with damaged strings, sizes and paths.

## Testing on one PC

Run two copies of the PC build with different title folders (`CIL2C_ROOT`) and, if wanted:

| Variable | Effect |
| --- | --- |
| `CM_PLAYER_NAME` | the player's name |
| `CM_NET_LOSS=15` | drop 15% of the packets sent |
| `CM_TRACE_THROWS=1` | print where every managed exception is thrown, also the ones the game ignores |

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
