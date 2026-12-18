# Portfolio Project Ideas

Hardware available: 2x PS3, Wii, Xbox One, PC.
Existing tools: cil2c (C# AOT → C99), PS3 RSX/Cell toolchain, IDA MCP, x64dbg MCP, PS3 MCP, Blender MCP, Charlie Murder PS3 port.

---

## Compiler / cil2c projects

1. **ManagedDoom via cil2c to PS3** — open-source C# DOOM engine, AOT compiled to Cell. "DOOM on PS3 via a custom C# compiler" is the kind of thing that goes viral. DOOM runs on everything, yours has the most interesting path there.

2. **Custom language → CIL → cil2c → PS3** — design a small language, write a compiler frontend that emits CIL, use cil2c as the backend. Own the full stack: language design → bytecode → C99 → native. A complete compiler course in one repo.

3. **cil2c → WebAssembly** — C# → C99 → Emscripten → browser. Run .NET games in a browser tab without Blazor. Demo with Charlie Murder's title screen playable on a webpage.

4. **cil2c → embedded / microcontrollers** — target ARM Cortex-M via arm-gcc. C# on a $2 STM32. Blink an LED with LINQ. The absurdity is the pitch.

5. **cil2c → retro console targets** — beyond PS3: target Wii (PowerPC via devkitPPC), Dreamcast (SH4), PSP (MIPS). Each new target is a headline. "C# runs on Wii" using hardware you actually own.

6. **cil2c AOT vs .NET NativeAOT benchmark suite** — head-to-head perf benchmarks on the same C# code, compare output sizes, startup time, throughput. Compiler nerds eat this up.

7. **C# game jam games → PS3 compilation showcase** — take 5-10 small open-source XNA/MonoGame jam entries, compile them all to PS3. A grid of screenshots proving the compiler generalizes beyond one game.

8. **Charlie Murder on Wii** — same cil2c pipeline but targeting Wii's Broadway (PowerPC) CPU and GX GPU. Same game, two retro consoles, one compiler. The side-by-side comparison is the portfolio piece.

9. **NES emulator in C# → running on PS3 and Wii** — write a NES emulator in managed C#, compile with cil2c to both consoles. Emulation inception on two platforms from one source.

## Cell / PS3 projects

10. **Real-time Cell SPU ray tracer** — IBM demoed this in 2006. Redo it with modern BVH acceleration. 6 SPUs crunching rays, RSX displaying. Shows you understand the hardest part of Cell.

11. **Cell SPU fluid simulation** — SPUs run Navier-Stokes, RSX renders particles. Real-time, interactive, visually stunning.

12. **Dual PS3 cluster compute** — network both PS3s together for distributed computation. 12 SPUs total. Distributed ray tracing, distributed physics sim, or brute-force password cracking demo.

13. **PS3 Linux revival** — Sony killed OtherOS. Bring it back via homebrew. Minimal Linux with modern touches, running on your hardware.

14. **PS3 media streamer** — PS3 app that streams games/video from your PC over LAN. RSX handles the decode and display. Practical homebrew that people would actually use.

15. **PS3 demoscene entry** — a 4KB or 64KB demo exploiting RSX shaders and SPU audio synthesis. The demoscene loves obscure hardware.

## Reverse engineering / AI projects

16. **AI reverse engineering pipeline** — Claude reads IDA disassembly via MCP, auto-names functions, documents structs, writes decompilation notes. Automated binary analysis. Nobody has shipped a good open-source version.

17. **Claude-powered CTF solver** — IDA MCP + x64dbg MCP + Claude in a loop. Feed it a binary CTF challenge, it finds the vuln, writes the exploit, captures the flag. Record the whole thing as a video.

18. **Automated binary diffing** — give Claude two versions of a binary (game patch, firmware update), it explains what changed in plain English. Useful for modders and security researchers.

19. **Live debug copilot** — x64dbg MCP watches your debug session in real time. Claude suggests breakpoints, explains the call stack, predicts what functions do before you step in. Ship as a plugin.

20. **Automated mod framework generator** — point it at a game binary, Claude via x64dbg finds hook points (render loop, input, game state), generates a mod SDK with documented signatures. One-click modding SDK for any game.

21. **Interactive RE notebook** — Jupyter-style interface: each cell is an IDA disassembly view, Claude annotation, or memory dump. Shareable reverse engineering write-ups with live analysis.

22. **Automated game translation toolkit** — Claude + IDA finds text strings and rendering calls in a foreign-language game, extracts, translates, patches. Fan translation in an afternoon.

23. **Xbox One game binary analysis** — use your Xbox One as the target. Analyze UWP game binaries, document undocumented APIs, map the runtime. Less explored than PS3/Wii RE.

## Cross-platform / networking

24. **Console-to-console DOOM deathmatch** — PS3 vs Wii over LAN, same C# DOOM source compiled to both via cil2c. The screenshot is unforgettable.

25. **Cross-console chat app** — text/voice chat between PS3 and Wii over your LAN. Simple but demonstrates networking on two different console architectures from shared C# code.

26. **Multiplayer game across 3 consoles** — PS3 + Wii + Xbox One all playing the same game together. Even a simple one (Pong, snake) — the fact that it works across three different architectures is the point.

27. **Distributed rendering across PS3 + Wii** — each console renders a portion of a scene, composited on PC. Heterogeneous GPU cluster from consumer hardware.

## Creative / visual

28. **PS3 as a Blender render node** — Blender MCP dispatches render tiles to Cell SPUs. Absurd but technically impressive and highly shareable.

29. **AI-generated PS3 game** — Claude designs, writes, and compiles a complete PS3 game from a text prompt. End-to-end AI game dev targeting exotic hardware. Film the whole process.

30. **Retro console shader playground** — live-edit shaders on PS3 RSX from your PC. Change code, see it update on the TV in real time. Visual, interactive, great for streams.

31. **PS3 music visualizer** — SPUs do FFT audio analysis, RSX renders reactive visuals. Hook it up to Spotify. Actually useful as a living room display.

32. **Console homebrew game engine** — package your XNA-on-RSX stack as a reusable engine. "Write C# games, run on PS3." Open source it and let others build on it.

## Tools / infrastructure

33. **PS3 MCP full dev workflow** — Claude writes code → compiles via cil2c → deploys to real PS3 via MCP → reads screen/memory → debugs → iterates. AI-driven console development, fully automated.

34. **Universal console deploy tool** — one CLI that deploys homebrew to PS3, Wii, or Xbox One. Detects console on network, formats the package, installs. `deploy --target ps3 mybuild/`.

35. **Automated console test farm** — both PS3s + Wii running automated test suites. CI pipeline that compiles, deploys, runs tests on real hardware, reports results. Screenshot the green checkmarks.

36. **Xbox One UWP homebrew toolkit** — Xbox One in dev mode runs UWP apps. Build a toolkit that makes deploying homebrew easy. Less saturated space than PS3/Wii homebrew.

## Exploitation / low-level security

37. **PS3 hypervisor exploit chain walkthrough** — document and reproduce known PS3 hypervisor exploits (geohot's, fail0verflow's) step by step with modern tooling. Use IDA MCP to annotate the HV binary, x64dbg-style analysis of the exploit flow. An educational deep-dive that shows you understand hardware security at the hypervisor level.

38. **Custom PS3 CFW module** — write a kernel plugin (sprx) that hooks syscalls on your PS3. Intercept file I/O, network calls, or memory allocations and log them. Basically build your own instrumentation framework for PS3. Demonstrates kernel-level programming on real hardware.

39. **Xbox One hypervisor research** — Xbox One runs Hyper-V. Document the boot chain, the security processor, the hypervisor surface. Even partial documentation of undocumented Xbox One internals would be significant — almost nobody has published thorough work here.

40. **Wii boot chain RE** — reverse engineer and document the Wii's boot process from power-on through boot0/boot1/boot2 to IOS to the system menu. Full annotated disassembly using IDA MCP. The Wii scene has folklore but not clean modern documentation.

41. **Console exploit development tutorial series** — using your three consoles as targets, create a series showing exploit dev techniques: ROP chains on PowerPC (PS3/Wii), return-to-libc on x86 (Xbox One UWP sandbox), heap exploitation. Real targets, not CTF toys.

## Operating systems / bare metal

42. **Minimal OS kernel on PS3** — not Linux, your own kernel. Boot on Cell, initialize SPUs, set up RSX, draw to screen, handle interrupts. A from-scratch OS on exotic hardware. The blog post alone would get attention.

43. **Wii as a network appliance** — write a bare-metal Wii program that acts as a network router/firewall/packet analyzer. Broadway is a real PowerPC, the Wii has ethernet (via USB adapter). Absurd, functional, memorable.

44. **PS3 SPU microkernel** — a real-time microkernel that schedules tasks across the 6 SPUs with message passing. Demonstrate with a producer-consumer pipeline: SPU0 decodes audio, SPU1-4 do physics, SPU5 prepares GPU commands. This is what Naughty Dog did for Uncharted — rebuild it from scratch and open source it.

45. **Bare-metal C# on PS3** — cil2c but skip the OS entirely. Compile C# to C, link against your own bare-metal runtime, boot directly on Cell. No GameOS, no Linux, no PSL1GHT. C# as a systems language on raw hardware.

## Emulation / preservation

46. **PS3 RSX GPU emulator/reimplementation** — a software rasterizer or Vulkan-backed RSX implementation. Even a partial one that runs simple homebrew would be a contribution to RPCS3-adjacent work. You already understand RSX's command buffer format from cmgfx.

47. **Wii GX GPU documentation tool** — write a tool that intercepts GX API calls on Wii homebrew and dumps the full GPU state: textures, vertex formats, TEV stages, matrices. A GPU debugger for Wii. Dolphin devs would love this.

48. **Cross-compile classic Xbox games to Xbox One** — original Xbox ran on x86. Take open-source Xbox homebrew, recompile targeting Xbox One's UWP runtime. "Original Xbox games running natively on Xbox One" without backward compat.

49. **Game preservation pipeline** — automated system that takes a commercial game disc, dumps it, identifies the engine/runtime, decompiles with IDA MCP, documents the binary, produces a clean room reimplementation skeleton. The legal minefield makes this controversial, which makes it attention-getting.

## Networking / distributed systems

50. **Console mesh network** — all your hardware (2 PS3s + Wii + Xbox One + PC) forms a peer-to-peer mesh. Each node discovers others, establishes encrypted channels, shares work. Demonstrate with a distributed hash table or a chat system. Five different CPU architectures talking to each other.

51. **PS3-to-PS3 shared memory** — use both PS3s' Cell processors to share a virtual address space over gigabit ethernet via RDMA-style DMA transfers. Present a unified memory model across two machines. This is basically building a mini-supercomputer, which is literally what the US Air Force did with PS3s.

52. **Console game server** — your PC serves as a matchmaking/relay server, the consoles are game clients. Build a simple multiplayer game (top-down shooter, battle royale on a tiny map) where every console in your house is a player. Stream the multi-screen setup.

## AI / machine learning on exotic hardware

53. **Neural network inference on Cell SPUs** — hand-write a matrix multiply kernel for SPU SIMD, load a small trained model (MNIST digit recognizer, style transfer), run inference on PS3. "AI on PS3" is a headline.

54. **AI plays PS3 games via MCP** — Claude sees the PS3 screen via `ps3mapi_screenshot`, reads memory via `ps3mapi_read_memory`, presses buttons via `press_button`. Build an AI agent that plays a PS3 game. Start with something simple (menu navigation, a puzzle game). Film it learning.

55. **Reinforcement learning on Wii** — same concept: an AI agent plays Wii homebrew games. The Wii's simplicity makes the feedback loop faster. Train on your actual hardware.

56. **LLM-guided decompilation** — feed IDA MCP output through Claude in structured passes: first pass names functions, second pass identifies data structures, third pass writes pseudocode, fourth pass writes compilable C. Each pass builds on the last. The output is a decompiled, compilable C project from a raw binary.

## Hardware hacking / electronics

57. **PS3 hardware mod documentation** — document the PS3's physical debug ports (JTAG, UART, SPI flash). Build a debug cable, dump the NOR/NAND flash, capture the boot log over UART. Photo-document the whole process. Hardware hacking content gets massive engagement.

58. **Custom PS3 controller firmware** — the DualShock 3 has an ARM microcontroller inside. Dump and reverse engineer its firmware. Write custom firmware that adds features (macro recording, rapid fire, custom LED patterns). Flash it and demo.

59. **Wii Bluetooth stack RE** — the Wii's Bluetooth implementation for Wiimotes is custom. Reverse engineer the IOS Bluetooth module, document the protocol extensions Nintendo added. Useful for the Dolphin emulator project.

60. **HDMI capture and analysis rig** — build a tool that captures HDMI output from your consoles, extracts frame timing data, measures input latency, detects frame drops. Useful for Digital Foundry-style technical analysis. Use it to benchmark your own ports.

## Ambitious combinations

61. **Full game engine: C# → cil2c → PS3 + Wii + WebAssembly** — a single C# game engine with backends for RSX (PS3), GX (Wii), and WebGL (browser). Write once, deploy to three wildly different targets. This is a thesis-level project and an instant job interview.

62. **AI decompiles a game, recompiles it to a different console** — Claude reverse engineers a Wii game binary with IDA MCP, produces C source, you compile it with appropriate changes to run on PS3 (or vice versa). Automated cross-platform porting via decompilation. Even a partial success is groundbreaking.

63. **Self-hosting cil2c** — make cil2c compile itself. The C# compiler compiles to CIL, cil2c turns that CIL into C, gcc compiles the C, and you now have a native cil2c that can compile more C#. A self-hosting AOT compiler is a serious credential.

64. **PS3 as a CI runner** — GitHub Actions self-hosted runner on PS3 Linux. Your CI pipeline compiles code on Cell. Every commit badge says "built on PlayStation 3." Technically useless, virally priceless.

65. **End-to-end AI game studio** — Claude designs a game (via conversation), writes the C# code, compiles via cil2c, deploys to PS3 via MCP, playtests by watching the screen and pressing buttons, files bugs against itself, fixes them, iterates until the game is playable. Film the entire thing unattended. The video is the portfolio piece.

---

## Priority picks (highest impact, most shareable)

**Viral / shareable:**
- ManagedDoom on PS3 — DOOM runs on everything, yours took the weirdest path
- Console-to-console DOOM deathmatch — the screenshot sells itself
- AI plays PS3 games via MCP — film it, instant YouTube content
- PS3 as a CI runner — the commit badge alone is worth it
- Self-hosting cil2c — serious compiler credential

**Technically deepest:**
- SPU ray tracer — visually impressive, Cell mastery
- PS3 SPU microkernel — Naughty Dog did this, you'd open-source it
- Bare-metal C# on PS3 — C# as a systems language, no OS
- Full game engine across PS3 + Wii + browser — thesis-level
- AI decompile → recompile cross-platform — even partial success is huge

**Most immediately useful:**
- AI RE pipeline — no open-source competition
- LLM-guided decompilation — structured multi-pass, shippable tool
- Live debug copilot — x64dbg plugin people would install today
- Console homebrew game engine — open source XNA-on-RSX for others
