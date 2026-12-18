# Xenia to RPCS3

Can the original Xbox 360 game, running in Xenia on a PC, play co-op with the PS3 port in RPCS3?
Written 2026-12-16 against `CMN2`.

**Verdict: not today, and no setting makes it work. It looks possible with a modified copy of the game
in Xenia Edge, but nothing has been run.** The two sides use different protocols. For playing,
the native PC build with RPCS3 gives the same match without this work.

**Next probe:** start the unmodified game once in Xenia Edge. If it does not reach the menu at a usable
speed, stop. No Xenia program was found under the user folder, so this needs a download (see below).

Labels: **[ran]** executed for this report, **[read]** read in code or on the linked page,
**[inferred]** a conclusion nobody has tested. Source was read at Edge `b27f2a9` (2026-12-16),
Canary `ff7fc3b` (2026-12-13) and the Netplay fork `c5a98a3` (2026-12-15).

## 1. Does the game run?

| Variant | Finding |
| --- | --- |
| Mainline | Crashes, labelled "XNA, WONTFIX"; the only report is from October 2022. [read: [issue 2014](https://github.com/xenia-project/game-compatibility/issues/2014)] |
| Canary | No report for this title. Another XNA title exits at once because `KeCreateUserMode` is missing (2026-11-30). [read: [issue 1270](https://github.com/xenia-canary/game-compatibility/issues/1270)] |
| Netplay fork | No report found. The same function is missing, so it should fail the same way. [inferred] |
| **Edge** | No report for this title. It has had the user-mode functions since 2026-09-18 ([commit](https://github.com/has207/xenia-edge/commit/11583551)). Its developer says XNA games "should all work" ([2026-11-06](https://github.com/has207/xenia-edge/issues/351)), and that Dust: An Elysian Tail boots but loads very slowly ([2026-12-01](https://github.com/xenia-canary/game-compatibility/issues/1270)). [read] |
| TrinityX360 (PS5, based on Canary) | **A user reports this game "launchable and playable", falling to about 17 fps** (2026-12-03, v1.0.8). One report, not on a PC. [read: [issue 82](https://github.com/grzegorz2047/TrinityX360/issues/82)] |

Imports of the game's own XNA runtime compared with the functions each source tree declares [ran, a text
comparison; a declared function can still be wrong]:

| | Edge | Canary | Netplay fork |
| --- | --- | --- | --- |
| Four `Ke*UserMode*` functions | present | **missing** | **missing** |
| Missing from `xam` (of 128) | 7, six of them system screens | 18, ten of them network functions | 8, one of them a network function |

Edge is therefore the only PC candidate.

## 2. What happens to the online calls?

* The game asks for `PlayerMatch` only. System Link is switched off by a constant. [read in the decompiled game]
* Its XNA library sends every session command through one native function in the XNA runtime.
  [read in the shipped library] The runtime imports the `XSession` message calls, XNet keys, QoS and sockets. [ran]

| Variant | Sessions | Traffic |
| --- | --- | --- |
| Edge | `XSession` create, search, join, modify and so on are implemented, without a Microsoft server. [read] | XNet is emulated down to encrypted frames, carried in UDP port 36020 between Edge copies. [read] |
| Netplay fork | Through a web service that can be self-hosted. [read: [README](https://github.com/AdrianCassar/xenia-canary)] | Guest sockets go to host sockets. [read] |
| Canary | Session and XNet functions are largely stubs or missing. [ran] | none useful |

So in Edge the calls should become a Live session that another Edge copy can find. [inferred] Our port
would not see it: a capture shows encrypted frames. Readable data exists only inside the emulator, and
below the XNA library it is XNA's undocumented native protocol.

Edge's defaults contact public relay and STUN servers and ask the router to open ports. For tests, set
`network_transport = "off"`, or `network_live_local_only = true` when sessions are needed. [read]

## 3. The three joins

| | (a) Translate XNA's protocol | (b) Our `Net` layer in the game's managed code | (c) Hook the XNA native call in Edge |
| --- | --- | --- | --- |
| Idea | A program that speaks both protocols | The game sends `CMN2` itself | Replace the one native command function with a `CMN2` implementation |
| In its favour | Game and emulator unchanged | With `network_transport = "off"`, Edge gives UDP sockets straight to the host, so **no emulator change should be needed**. The runtime ships a full `Socket` class with broadcast and polling. [read; result inferred] | Game unchanged. 12 input and 9 output session commands, plus create, find and join. [read] |
| Unknown | The whole wire format: handshake, reliability, host change, voice | Whether the runtime lets game code use `Socket` (its methods carry an internal-visibility attribute); whether a changed library or `game.exe` is accepted | Exact command layouts; finding and hooking the function; async results |
| First probe that could kill it | Two Edge copies in one match, logging at the guest socket calls. If they cannot join each other, stop | A patched game that sends one UDP broadcast, with a listener on the PC. If nothing arrives, stop | Log the command numbers while hosting. If they do not match the library, stop |
| Size | Largest; open-ended reverse engineering | Smallest: the `Net` layer exists, plus a socket shim and repackaging | Medium: a C++ copy of the session layer and a private Edge build |
| Order | Do not start | First, if the boot test passes | Fallback if (b) is refused |

For (b) and (c) the game's own messages should match: both sides run the same game logic, and XNA's
packet writer is a `BinaryWriter`. Its float handling differs in form from ours and was not compared
byte by byte. [inferred] The earlier claim that a bridge *must* reverse engineer XNA's protocol holds
only for (a).

**Gain over the native PC build with RPCS3:** proof that the original Xbox code can play with the port,
which is a good portfolio story. For players there is none: more setup, probably lower speed, the same
match. With (b) the Xbox copy is also no longer unmodified.

## 4. Licences

| Code | Terms |
| --- | --- |
| Mainline, Canary, Netplay fork, Edge | BSD 3-Clause: use and change freely. When passing on source or binaries, keep the copyright notice, conditions and disclaimer; do not use the names for endorsement. [read for Canary and Edge; the Netplay file begins the same; mainline from the shared origin] |
| TrinityX360 | GPL-3.0: passing on a program that contains its code brings GPL terms for the whole program. Read it for ideas, or take the same thing from Edge. [read: repository licence] |

Private use triggers neither set of distribution terms. [inferred, not legal advice] Bundled third-party
libraries have their own licences. The game and Microsoft's XNA files are not covered by any of this
and must stay out of the repository.

## The boot test

Needs the owner's decision: `xenia_edge_20261216.4_windows.zip`, 17,156,203 bytes (about 17 MB), from the
[official releases](https://github.com/has207/xenia-edge/releases). Builds appear several times a day, so
the name may change. The extracted game files are already on this PC.

1. Set `network_transport = "off"` before the first game start.
2. Start the game. Record whether it reaches the menu, then the first fight, and the frame rate.
3. Only if that works: the one-packet test of (b).

## Not confirmed

* That the game starts in Edge on a PC, and at what speed. Nothing was run in an emulator.
* That XNA sessions work between two Edge copies; no report was found.
* That game code may open a socket, or that a modified game file is accepted.
* Canary and the Netplay fork were judged from source, not by running them.
