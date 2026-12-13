# Architecture

The goal: the Xbox 360 build of Charlie Murder running natively on a real PlayStation 3,
with no emulator and no Microsoft runtime files. [ANALYSIS.md](ANALYSIS.md) explains why the
input is the game's CIL assembly rather than its PowerPC executable.

```mermaid
flowchart LR
  subgraph PC["On a PC (build time)"]
    PKG["Your XBLA package<br/>(STFS LIVE)"] --> EXT["tools/extract_package.py"]
    EXT --> CIL["game.exe<br/>(CIL, 1.6 MB)"]
    EXT --> XNB["Content/*.xnb, sfx/*.xwb<br/>(Xbox 360 formats)"]
    CIL --> CC["compiler/ cil2c<br/>CIL to C, whole program"]
    BCL["bcl/ corelib<br/>(C#)"] --> CC
    XNA["xna/ XNA 4.0 subset<br/>(C#)"] --> CC
    XNB --> CONV["content/ converter"]
  end
  subgraph PS3["On the PS3 (PSL1GHT)"]
    CC --> GCC["ppu-gcc -O2"]
    RT["runtime/ GC, types,<br/>exceptions, threads"] --> GCC
    NAT["xna native backends:<br/>RSX, audio, pad, storage"] --> GCC
    GCC --> SELF["EBOOT / SELF"]
    CONV --> DATA["RSX textures, RSX fragment<br/>programs, PCM/ADPCM banks"]
  end
```

## Components

### `compiler/` – cil2c
An ahead-of-time compiler from CIL to portable C99, written in C# on
`System.Reflection.Metadata`.

* Whole program: the game, the BCL replacement and the XNA replacement are compiled together,
  so every generic instantiation is known, unused code is dropped and virtual calls with a
  single target become direct calls.
* Type references are resolved by name to the replacement assemblies, so the game binary is
  used exactly as shipped.
* Output is plain C, so the same program builds with MSVC/clang for a fast PC test loop and
  with `ppu-gcc` for the PS3.

### `runtime/` – the C runtime
* Object model: one header word (type pointer) per object, vtables and interface maps generated
  by cil2c.
* GC: non-moving mark and sweep with precise heap layouts from cil2c and conservative stack
  scanning. Threads stop at safepoints that cil2c places on loop back-edges and calls, because
  lv2 has no signals to suspend threads with.
* Exceptions: `setjmp`/`longjmp` per protected region, with `finally` and filters lowered by
  cil2c.
* Threads, monitors, `Interlocked`: lv2 `sys_ppu_thread`, `sys_mutex`, `sys_cond`, and PPC
  `lwarx`/`stwcx.` on the PS3; Win32 on the PC.

### `bcl/` – corelib
A from-scratch subset of `mscorlib`, `System` and `System.Core` written in C#, covering only
what the game and the XNA layer use (measured, see `docs/API-SURFACE.md`).

### `xna/` – XNA Framework 4.0 subset
The XNA API the game calls, in C#, over small native backends:

| Area | PS3 backend |
| --- | --- |
| Graphics (`SpriteBatch`, `Texture2D`, `RenderTarget2D`, `Effect`) | RSX command buffers through PSL1GHT `librsx`; render targets in RSX local memory |
| Effects | The Xbox 360 effect binaries hold Xenos shader microcode. The converter translates each one to an RSX (NV40-class) fragment program at build time. |
| Audio (XACT `AudioEngine`/`SoundBank`/`WaveBank`/`Cue`) | Software mixer feeding `libaudio`. XMA is decoded at build time first; decoding XMA on an SPU comes later. |
| Input (`GamePad`) | `libpad` (DualShock 3 mapped to the 360 layout) |
| Storage | Files under the game's data folder on the HDD |
| GamerServices, Net, Xdk | Local profile only; Xbox Live features return "offline" |

### `content/` – Xbox 360 content converter
Turns the Xbox 360 XNB and XACT files into data the PS3 runtime loads directly: textures
untiled from the Xenos layout, endian-swapped and re-swizzled for RSX; effects translated as
above; wave banks decoded. The PC build of the game is a ready-made check: its textures must
match the converted 360 textures pixel for pixel.

### `ps3/`
PSL1GHT makefiles and packaging. Every build is tested in RPCS3 first, then on real hardware.

## Budgets and risks

| Risk | Plan |
| --- | --- |
| Memory: about 213 MB of main RAM is available to a PS3 game, versus 512 MB shared on the 360 | Textures and render targets live in the 256 MB of RSX memory; the game already loads levels in groups |
| CIL features with no simple C form (generic virtual methods, filters, `ldftn` on generics) | Measure first (API-SURFACE.md), implement what the game uses |
| GC pauses on an in-order PPU | Non-moving collector, few allocations per frame; generations later if needed |
| Xenos to RSX shader translation | About 18 small 2D post effects; validated against the PC build's output |
