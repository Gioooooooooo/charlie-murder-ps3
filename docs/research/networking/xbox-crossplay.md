# Xbox cross-play

How an Xbox could join co-op games with the PS3 and RPCS3 versions. Written 2026-12-16 against
`main` at `b73b0a5` (wire format `CMN2`).

**Recommendation: run our own port on an Xbox One or Series console in Developer Mode, as a UWP app
with a Direct3D 11 backend.** It already speaks the protocol. The original Xbox 360 game cannot join.

Labels: **[ran]** executed for this report, **[read]** read in code or on the linked page,
**[inferred]** a conclusion nobody has tested.

## Which Xbox each route needs

| Route | Console | Verdict |
| --- | --- | --- |
| A. Our port as a UWP app | Any retail Xbox One (original, S, X) or Series S/X, in Developer Mode | Recommended |
| B1. The original game, unmodified | Any Xbox 360 | Impossible |
| B2. The original game with our `Net` layer | Xbox 360 with RGH or JTAG only | Possible, two unknowns; only if such a console is at hand |
| B3. Our generated C built for the 360 | Xbox 360 with RGH or JTAG only | Not worth it: a third platform port |
| B4. A bridge to Xenia | No console (PC) | Not worth it: the PC build already covers PC players |

## What was run

The prototype is in a separate folder outside this repository, because its output contains code and
shaders derived from the game. It compiles the unchanged runtime, XNA layer and cil2c output of
`b73b0a5`; it has no protocol code of its own.

| Check | Result |
| --- | --- |
| All 14 converted effects, GLSL to HLSL, compiled offline for `ps_4_0` | all compile |
| New Direct3D 11 backend (`cmgfx.h`, 742 lines) in a desktop program | runs at 60 fps on integrated graphics |
| The same against the OpenGL backend: same seed, input and lockstep, 9 screenshots from logo to first fight | mean difference at most 0.23 of 255, largest 6; no pixel off by more than 8 (made with the `10cf8e3` game code; the graphics code has not changed since) |
| OpenGL build hosts, Direct3D build joins through Quick Match (`CMN2`, one PC) | joined, character choices shown on both, first fight played together at 60 fps; the joiner got "session no longer available" when the host quit |
| Find/Found sent by a separate Python program | answered, with the right player count |
| A `CMN1` search sent to a `CMN2` host | ignored |
| Memory of the Direct3D desktop program, up to the first fight | 352 MB private at its peak |
| The whole game compiled and linked for UWP x64 with the installed Visual Studio 2022 and SDK 26100 | succeeds; a 1.6 MB `.appx` without game data is made |

**Not run:**

* The UWP program has never been started. Installing it needs Developer Mode or a trusted certificate,
  which are system settings. Its CoreWindow, file overlay, controller and XAudio2 code is only compiled.
* Nothing ran on an Xbox.
* No session between a PC and a PS3 build (little-endian with big-endian) was tried.

## Route A: our port on Xbox One / Series

### What the platform gives

| Topic | Finding |
| --- | --- |
| Developer Mode | Works on any retail Xbox One or Series console through the Xbox Dev Mode app; needs a Partner Center developer account. Retail games do not run while it is on; Dev Home switches back. [read: [activation](https://learn.microsoft.com/en-us/previous-versions/windows/uwp/xbox-apps/devkit-activation)] |
| Cost | The $19 fee is waived for new individual accounts, only when starting at storedeveloper.microsoft.com; a government ID and a selfie are required. The page does not mention Developer Mode, so whether the free account activates a console is **unconfirmed**. [read: [registration](https://learn.microsoft.com/en-us/windows/apps/publish/whats-new-individual-developer)] |
| Activation trouble | Some 2026 forum reports of failing activation were found, but could not be re-checked. Treat as a risk. |
| Memory | 5 GB as a game, 1 GB as an app. [read: [resources](https://learn.microsoft.com/en-us/previous-versions/windows/uwp/xbox-apps/system-resource-allocation)] The 352 MB measured on the PC fits both. [inferred] |
| Graphics | Direct3D 11 at feature level 10.1 on Xbox One, 11.0 on Series. [read: same page] The backend asks for 10.0 or higher, with shader model 4.0. |
| Sockets | Winsock, `sendto`, `recvfrom` and `gethostbyname` are allowed in UWP. [read: [API list](https://learn.microsoft.com/en-us/uwp/win32-and-com/win32-apis)] LAN traffic needs `privateNetworkClientServer`. [read: [capabilities](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/app-capability-declarations)] |
| Ports | 57344 to 65535 are blocked; 3174 to 3177 are in the permitted range. [read: [known issues](https://learn.microsoft.com/en-us/previous-versions/windows/uwp/xbox-apps/known-issues)] |
| Broadcast | RetroArch's LAN search uses the same method and it ships for Xbox. [read] **Receiving a broadcast on an Xbox was not confirmed anywhere.** |
| Input, sound | XInput 1.4 and XAudio2 2.9 are available. [read] `waveOut`, which the PC build uses, is not on the allowed list. [read] |
| Files | The package folder is read-only; `LocalState` is writable. Converted content is about 1.3 GB, largest file 541 MB. Microsoft's Store limit is 25 GB; a limit for sideloaded packages was not found. [read, sizes measured] |
| Installing | Through the console's Device Portal web page; community guides use self-signed packages. [read] |

Direct3D 11 was chosen over ANGLE or Mesa: it needs no third-party binaries, covers every console,
and the backend now exists.

### What had to be replaced

| Part | On UWP | State |
| --- | --- | --- |
| Generated game code, `runtime/`, `NetworkSession`, `NetTransport`, mixer | unchanged | compiles |
| `xna_net.c` | unchanged | compiles |
| `cmgfx_pc.c` (window, OpenGL, GLSL) | Direct3D 11 backend; CoreWindow swap chain | Direct3D part ran on the desktop, swap chain only compiled |
| `.glsl` effects | compiled offline, found by a hash of the GLSL text | ran |
| `cmaudio_pc.c` (`waveOut`) | XAudio2, about 90 lines | compiled |
| `LoadLibrary` of XInput, keyboard, `getenv` | a 30-line header forced into each file | compiled |
| File paths | `fopen` looks in `LocalState`, then in the package | compiled |
| `crash_pc.c` (DbgHelp) | left out; use Device Portal crash dumps | - |

Still missing: handling suspend and resume (the console closes sockets and the Direct3D device may
be lost), and showing the player's Xbox name (`player_name.txt` works).

## Route B: the original Xbox 360 game

* Online co-op always uses `PlayerMatch`, which needs Xbox LIVE. System Link is never used, so there is
  no LAN traffic to answer. [read in the game]
* A retail 360 encrypts and authenticates its packets and forbids turning that off. [read in
  [Xenia Edge's reimplementation](https://github.com/has207/xenia-edge), not in Microsoft documentation]
* XNA's session protocol is inside native code, and no documentation of it was found. [read]
  Whether LIVE matchmaking still works for this title was not determined.
* **RGH or JTAG:** the game is .NET code, so `game.exe` could in principle be rebuilt on our `Net` layer.
  The shipped runtime contains a `Socket` class. [read] Unknown: whether game code may use it, and whether
  its sockets can be marked insecure. First probe: a tiny program that broadcasts one UDP packet to a PC.
  If nothing arrives, stop.
* **Xenia:** mainline lists the game as crashing
  ([report from 2022](https://github.com/xenia-project/game-compatibility/issues/2014)). Edge may run it, but
  no report was found. A bridge would still need XNA's protocol reverse engineered.

## Protocol between PS3 and x64

No byte-order problem was found. [read; not run between the two platforms]

* Every packet goes through `BinaryWriter` / `BinaryReader`, which shift bytes explicitly and always
  use little-endian. Floats are converted through integers of the same size. Addresses and ports are
  converted at the socket.
* Co-op sends state; it is not lockstep. Each machine owns its players, the host owns enemies, loot
  and level changes. Random numbers and floats need not match between machines.
* Some values are indexes into the game's raw data files, so both sides need the same files.

Risks, in order:

1. **Changing load group online** (for example street to bar). An earlier version would have hung here;
   `main` contains a fix that has only been tested in simulation. Test with two PC copies first.
2. **Discovery between machines.** Every test so far used one PC. A PC host needs UDP 3174 to 3177
   open, and the per-adapter broadcast assumes a /24 network.
3. **Different builds can join each other.** Only the magic and the game's own version number are
   checked. A build and content hash in Find and Join would prevent it.
4. **Long loads.** A machine that is silent for 30 seconds is dropped.

Seen while testing: a Custom Match (private) host answered one search right after it was created,
then stopped. Probably the private slots are set just after the session opens. [inferred]

## Plan

| Step | Work | Needs |
| --- | --- | --- |
| 1 | PC build with the PS3 build in RPCS3: the first mixed-endian session | nothing new |
| 2 | Two PC copies through a load-group change | nothing new |
| 3 | Activate Developer Mode, set up Device Portal | the owner (account, ID, console) |
| 4 | Sign the package with a self-signed test certificate, add the game data, install through Device Portal, set its type to Game | step 3; about 3 GB free on the PC |
| 5 | On the console: picture, controller, sound, then whether a PC host appears in Quick Match | step 4; the first run of the UWP code, so expect fixes |
| 6 | If broadcasts do not arrive: let the app search the known subnet address by address, or enter an address | step 5 |
| 7 | Suspend and resume, real PS3 with Xbox, then move the backend into this repository | step 5 |

Step 5 decides the route. Steps 1 and 2 are worth doing whatever happens with the Xbox.

Never commit the compiled effect table or the package: both are derived from the game.
