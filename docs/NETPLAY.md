# LAN co-op

The game's own online menus work over the local network: **Xbox LIVE Match > Quick Match** joins an
open game on the LAN, or hosts one if there is none. No server or account is needed.

`Microsoft.Xna.Framework.Net` is implemented in the XNA layer, so the game itself is unchanged:

| File | Contents |
| --- | --- |
| `xna/Xna/NetworkSession.cs` | Creating, finding and joining sessions; the player list; events |
| `xna/Xna/NetTransport.cs` | Packet format; reliable, ordered delivery; splitting of long messages |
| `xna/Xna/Net.cs` | Players, `PacketReader`/`PacketWriter`, session properties |
| `xna/native/xna_net.c` | UDP sockets: Winsock on the PC, PSL1GHT's libnet on the PS3 |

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
* Packets start with `CMN2`. Builds from before this format (`CMN1`) cannot see newer ones.
* The random number in a player's Join packet is part of every later packet. It keeps packets of an
  earlier visit apart and stops a stranger who knows only the session id. It is not encryption:
  someone who can read the traffic can forge it.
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

## Not done

* Invitations, and play over the internet. Private games (Custom Match) never answer a search, so
  without invitations nobody can join one yet.
* Adding a second local player to an online session is implemented but untested: the XNA layer signs
  in one profile.

## Automatic tests

`python tests/netplay/run_tests.py` compiles the session layer through cil2c and runs 2 to 4 simulated
machines in virtual time: lost, repeated, delayed and reordered packets, stalls of 25 s and more,
quitting, crashing, rejoining, simultaneous searches and hostile packets. It needs no game files.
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
