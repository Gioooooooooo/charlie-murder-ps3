# Charlie Murder → PlayStation 3

**The Xbox 360 (XBLA) build of Ska Studios' _Charlie Murder_, compiled ahead of time from its
.NET CIL into native Cell PPU code and drawn by the RSX. It targets a real PS3, with no emulator
and no Microsoft runtime.**

> **Status: playable on a real PS3, work in progress.** The game's CIL, compiled to C by
> cil2c together with the replacement BCL and XNA layer, runs as a native PS3 program on a
> retail console (PS3HEN 4.93), in RPCS3 and on a PC (OpenGL), with the game's pixel shaders
> translated from Xenos microcode and its XACT audio decoded and mixed on the PPU. A
> hand-played session on the PS3 ran 52,238 frames (about 15.7 minutes) with sound at an
> average of 56.9 fps (median 59.7) and no audio underruns. See
> [docs/BOOT.md](docs/BOOT.md) and, for frame rates, memory and screenshots,
> [docs/BENCHMARKS.md](docs/BENCHMARKS.md). Every number in this README comes from a tool in
> this repository run on the retail package or from the game's own log. Nothing here is an
> estimate.
>
> | Benchmark | Frames | Avg FPS | Median | Samples at 59+ fps | Worst sample | Audio |
> | --- | ---: | ---: | ---: | ---: | ---: | --- |
> | **Real PS3**, hand-played | 52,238 | **56.9** | 59.7 | 70 % | 29.0 | on, 0 underruns |
> | RPCS3 (LLVM, Vulkan, i5-1235U), scripted | 9,000 | 58.6 | 60.0 | 83 % | 21.5 | silent build |

![Frame rate on a real PS3 over a 52,238-frame session: mostly 60 fps, one 90-second stretch at 30 fps](docs/benchmarks/ps3_fps.svg)

| | | |
| :---: | :---: | :---: |
| ![Title screen at 60 fps](docs/benchmarks/01-title-screen.png) | ![Main menu at 60 fps](docs/benchmarks/02-main-menu.png) | ![Character select at 60 fps](docs/benchmarks/03-character-select.png) |
| Title screen | Main menu | Character select |
| ![Opening level in hell](docs/benchmarks/04-hell-tutorial.png) | ![Street scene with the band](docs/benchmarks/05-street-crowd.png) | ![Street fight with zombies](docs/benchmarks/06-street-frame-drop.png) |
| Opening level | Street, after the opening cutscene | First street level, the heaviest scene measured |

<sub>Screenshots: the PS3 build running in RPCS3, with RPCS3's performance overlay at the top
left ([details](docs/BENCHMARKS.md#screenshots)). The chart is from the real console.</sub>

### Make a PS3 `.pkg` from your own copy (Windows)

Download **CharlieMurderPS3-PKG-Builder.zip** from [Releases](../../releases), unzip it, and drag
your Charlie Murder XBLA package (or the folder extracted from it) onto
`Make Charlie Murder PKG.bat`. It extracts the package, converts the content, compiles the game
with cil2c and the PS3 toolchain (set up automatically in WSL on first run), and writes
`Charlie Murder (PS3).pkg` for HEN/CFW consoles and RPCS3. You need your own XEX unpacker
(e.g. XexTool.exe; nothing here ships keys) and, for sound, FFmpeg. The release contains no
game code or data: everything is built on your PC from your copy. Details in
[builder/README.txt](builder/README.txt).

---

## Contents

1. [Verified so far](#verified-so-far)
2. [The problem: what an XNA game on the Xbox 360 actually is](#1-the-problem-what-an-xna-game-on-the-xbox-360-actually-is)
3. [The pipeline](#2-the-pipeline)
4. [Stage 1: getting the CIL out of the package](#3-stage-1-getting-the-cil-out-of-the-package)
5. [Stage 2: measuring the CIL](#4-stage-2-measuring-the-cil)
6. [Stage 3: cil2c, CIL to C](#5-stage-3-cil2c-cil-to-c)
7. [Stage 4: converting Xbox 360 content for the RSX](#6-stage-4-converting-xbox-360-content-for-the-rsx)
8. [Stage 5: the PS3 side](#7-stage-5-the-ps3-side)
9. [Roadmap](#8-roadmap)
10. [Building and reproducing](#9-building-and-reproducing)
11. [Repository layout](#10-repository-layout)
12. [Scope, legal and credits](#11-scope-legal-and-credits)

---

## Verified so far

| Milestone | Result | Details |
| --- | --- | --- |
| STFS package extraction | 983 files; every 4 KiB block checked against its SHA-1 in the hash tree | [§3](#31-stfs-the-xbla-container) |
| Managed assembly carved out of `game.exe.xex` | 1,616,384-byte I386 / ILOnly PE, metadata `v2.0.50727` | [§3.3](#33-the-assembly-inside-the-xex) |
| CIL measured | 659 types, 5,609 methods, 353,423 IL instructions using 123 of the 218 opcodes | [API-SURFACE.md](docs/API-SURFACE.md) |
| Replacement-library to-do list | 176 BCL members (8,122 IL sites) and 298 XNA members (16,315 IL sites) | [§4](#4-stage-2-measuring-the-cil) |
| Xbox 360 textures converted to RSX format | **482 of 487 pixel-identical** to the Steam PC build; the other 5 traced to art differences between the builds | [§6.4](#64-verification-against-the-pc-build) |
| Effects | 15 of 15 parsed (fx_2_0 container, CTAB) and their Xenos microcode disassembled | [§6.5](#65-effects-and-xenos-microcode) |
| Audio | 4 of 4 XACT wave/sound bank pairs parsed; 655 wave entries, all XMA, decoded at build time and mixed at run time (64 voices, 48 kHz, streamed music) | [§6.6](#66-xact-audio) |
| PS3 toolchain | `powerpc64-ps3-elf-gcc` 13.2 + PSL1GHT + `cgcomp` | [§7.1](#71-toolchain) |
| RSX bring-up | Cg-shaded textured quad, double-buffered with vsync. 60 FPS for 23,326 frames in RPCS3, frame readback checked on the PPU, DualShock input working | [§7.2](#72-rsx-bring-up-ps3hello_rsx) |
| Runtime portability | `runtime/*.c` compiles with `ppu-gcc -O2 -std=c99 -mcpu=cell` (big-endian, LP64) | [§7.4](#74-runtime-portability) |
| cil2c | 38/38 differential tests (19 programs, 2 IL configurations) print the same as .NET 9 | [COMPILER.md](docs/COMPILER.md) |
| Whole game linked | 178/178 TypeRefs and 747/747 MemberRef rows bound against the corlib and the XNA layer; 8,985 methods compiled to C | [BOOT.md](docs/BOOT.md) |
| PC boot | logos, title screen, menus, character select and the first level at 60 fps (MSVC `/O2`, OpenGL) | [BOOT.md](docs/BOOT.md#results) |
| Web browser | the same C as WebAssembly with WebGL 2: menus, character select and the first levels at 60 fps with sound; online play through a website (tested with two copies, CellLink's scripts and its relay) | [web/README.md](web/README.md) |
| PS3 boot in RPCS3 | the same sequence as a PSL1GHT `EBOOT.BIN` (interpreter PPU); 60 fps on the title screen | [BOOT.md](docs/BOOT.md#ps3-in-rpcs3-interpreter-ppu-vulkan) |
| RPCS3 benchmarks | LLVM PPU recompiler, Vulkan, i5-1235U + Iris Xe: 59.3 / 59.7 / 57.1 fps average over the menus, the opening level and the first street level (9,000 frames); screenshots with RPCS3's performance overlay | [BENCHMARKS.md](docs/BENCHMARKS.md#rpcs3) |
| **Real PS3** | retail console, PS3HEN on 4.93, installed to `dev_hdd0` and started from the XMB. A 52,238-frame session played by hand with a DualShock 3: 56.9 fps average, 59.7 median; managed heap at most 16.5 MB; 208 MB of textures in RSX memory; sound with 0 underruns over 940 s | [BENCHMARKS.md](docs/BENCHMARKS.md#real-ps3) |
| PS3 `.pkg` builder | drag-and-drop Windows tool ([release](../../releases/tag/builder-v0.1.0)); a run on the retail package produced a finalized 1.39 GB `.pkg` | [builder/README.txt](builder/README.txt) |

---

## 1. The problem: what an XNA game on the Xbox 360 actually is

Charlie Murder was written in C# on XNA Game Studio 4.0. On the Xbox 360, XBLA XNA titles do
not ship native game code. Here is what the package (title ID `58410B83`) contains:

```
LIVE package (STFS, content type 0x000D0000 = Arcade title, 94,134 blocks)
├── default.xex          TitleLauncher.pe   base 0x82000000, 161 xboxkrnl.exe imports, LZX-compressed
├── HostLoader.dll       native loader used by the launcher
├── Runtime/v4.0/        .NET Compact Framework for Xbox 360 + XNA Framework 4.0
│   ├── RuntimeHost.xex  the CLR, including the JIT that emits PowerPC (3,842,048 bytes)
│   ├── NetCFUserMode.dll
│   ├── mscorlib.dll.xex, System.dll.xex, System.Core.dll.xex, System.Xml*.dll.xex
│   ├── MXF.dll.xex, MXF.Game, MXF.Graphics, MXF.Xact, MXF.Storage, MXF.GamerServices,
│   │   MXF.Net, MXF.Avatar, MXF.Video, MXF.Input.Touch, MXF.Xdk   (Microsoft.Xna.Framework.*)
│   └── *.nlp.xex        NLS sorting/encoding tables
├── game.exe.xex         StubBin.dll  base 0x841E0000: a native wrapper whose image carries...
│   └── +0x30000         ...an x86 PE with a CLI header: the managed assembly "game"
└── Content/             502 .xnb + XACT (.xgs/.xsb/.xwb), plus the game's own data files
```

The PowerPC code that runs on a retail Xbox 360 is **Microsoft's runtime**. The .NET Compact
Framework JIT-compiles the game's CIL into PowerPC at run time. That rules out the method
behind most current Xbox 360 ports, static recompilation of the XEX (XenonRecomp, ReXGlue),
because recompiling `default.xex` would only recompile the CLR. The game's code only becomes
PowerPC after the JIT runs, at run time.

The game's code does exist complete in one place: the CIL assembly. CIL is fully typed,
platform-neutral and described by ECMA-335 metadata, so this project compiles **that** ahead of
time for the PS3's Cell PPU and replaces everything Microsoft provided: the CLR, the base class
library and XNA.

## 2. The pipeline

```mermaid
flowchart LR
  subgraph PC["Build time, on a PC"]
    PKG["XBLA package<br/>(STFS LIVE)"] -->|tools/stfs_extract.py<br/>SHA-1 per block| FILES["983 files"]
    FILES -->|XEX2 unpack<br/>AES-128 + LZX| IMG["StubBin.dll image"]
    IMG -->|tools/extract_package.py<br/>CLI header scan| CIL["game.exe<br/>CIL, 1.6 MB"]
    CIL --> SURF["tools/cilsurface<br/>API + opcode census"]
    CIL --> CC["compiler/ cil2c<br/>whole-program CIL to C"]
    COR["runtime/corlib<br/>C# BCL subset"] --> CC
    XNAC["xna/<br/>C# XNA 4.0 subset"] --> CC
    FILES -->|content/<br/>XNB, LZX, Xenos| CONV["converter"]
  end
  subgraph PS3["Run time, on the PS3 (PSL1GHT)"]
    CC -->|ppu-gcc 13.2 -O2| ELF["EBOOT / SELF"]
    RT["runtime/<br/>GC, EH, type info, threads"] --> ELF
    GFX["xna/native/rsx<br/>GCM sprite backend"] --> ELF
    CONV --> DATA[".rsxt textures<br/>RSX fragment programs<br/>decoded audio"]
    DATA --> ELF
  end
```

## 3. Stage 1: getting the CIL out of the package

### 3.1 STFS, the XBLA container

[`tools/stfs_extract.py`](tools/stfs_extract.py) is a self-contained STFS reader. It verifies
every data block it reads against the SHA-1 stored in the level-0 hash table, so a wrong
block-address calculation fails loudly instead of producing garbage.

| Offset | Field | This package |
| --- | --- | --- |
| `0x000` | magic | `LIVE` |
| `0x340` | header size (u32 BE) | `0xAD0E`; data starts at the next 4 KiB boundary, `0xB000` |
| `0x344` | content type (u32 BE) | `0x000D0000` (Arcade title) |
| `0x379` | STFS volume descriptor (`0x24` bytes) | |
| `+0x02` | block separation | `0x01`: "female", one copy of each hash table |
| `+0x03` | file table block count (u16 **LE**) | 16 |
| `+0x05` | file table first block (u24 **LE**) | 0 |
| `+0x08` | top hash table SHA-1 | |
| `+0x1C` | allocated blocks (u32 BE) | 94,134, so the hash tree has 3 levels |

Data blocks are interleaved with hash tables. One level-0 table covers `0xAA` (170) blocks,
one level-1 table covers `0x70E4` (28,900) and a level-2 table sits above them. A data
block's position in the file (`s` = 0 for female packages, 1 for male packages, which keep
two copies of each table and select the active one with status bit `0x40`):

```python
r = (((n + 0xAA) // 0xAA) << s) + n
if n < 0xAA:       backing = r
elif n < 0x70E4:   backing = r + (((n + 0x70E4) // 0x70E4) << s)
else:              backing = (1 << s) + r + (((n + 0x70E4) // 0x70E4) << s)
offset = (backing << 12) + 0xB000
```

Each `0x18`-byte hash entry holds `SHA-1(block)`, a status byte and the next block in the chain
(u24 BE). File table records are `0x40` bytes: name (`0x28`), flags (low 6 bits = name length,
`0x40` = blocks are consecutive, `0x80` = directory), valid and allocated block counts and the
first block (u24 LE), parent directory index (s16 BE, `-1` = root) and file size (u32 BE).

### 3.2 XEX2

The XEX images are unpacked with an external tool, because this repository ships no keys. The
steps match Xenia's loader. The file key in the security info is decrypted with AES-128-ECB
into the session key, the image is decrypted with AES-128-CBC (IV = 0), and it is then
decompressed. `default.xex` uses "normal" compression (LZX). `game.exe.xex` uses "basic"
compression (data/zero-fill block pairs) and expands to 2,293,760 bytes.

### 3.3 The assembly inside the XEX

[`tools/extract_package.py`](tools/extract_package.py) scans the unpacked image for a second
`MZ`/`PE\0\0` header whose optional header has a non-empty **data directory 14** (the CLI
header). It cuts the image at `max(PointerToRawData + SizeOfRawData)` over the section table
(`.text` `0x18A000` raw bytes, `.rsrc`, `.reloc`):

```
offset 0x30000 in the StubBin.dll image   machine 0x014C (I386), CorFlags ILOnly
metadata root "BSJB", version string v2.0.50727
assembly  game, Version=1.0.0.0         entry point  void Main(string[])
references mscorlib/System/System.Core 2.0.5.0 (7cec85d7bea7798e, Compact Framework profile)
           Microsoft.Xna.Framework{,.Game,.Graphics,.Xact,.Storage,.GamerServices,.Net,.Xdk} 4.0.0.0
```

## 4. Stage 2: measuring the CIL

[`tools/cilsurface`](tools/cilsurface) is a .NET 9 tool built on `System.Reflection.Metadata`. It
walks the ECMA-335 tables (`TypeDef` 0x02, `MethodDef` 0x06, `TypeRef` 0x01, `MemberRef` 0x0A,
`TypeSpec` 0x1B, `MethodSpec` 0x2B). It decodes every method body instruction by instruction,
resolves each token and decodes signatures with an `ISignatureTypeProvider`. Its output,
[docs/API-SURFACE.md](docs/API-SURFACE.md), is the measured to-do list for the compiler and the
replacement libraries.

| Measurement | Value |
| --- | ---: |
| Game types / methods (all with IL bodies) | 659 / 5,609 |
| IL code bytes / IL instructions | 1,087,527 / 353,423 |
| Distinct opcodes used | 123 of 218 |
| Distinct framework members referenced | 474 (from 747 `MemberRef` rows) |
| BCL members (mscorlib, System, System.Core) | 176, used at 8,122 IL sites |
| XNA members | 298, used at 16,315 IL sites |
| Generic instantiations | 111 (31 with a value-type argument) |

The compiler's workload is shaped by what is **absent** as much as by what is present:

| Feature | Count | Consequence |
| --- | ---: | --- |
| `calli`, `localloc`, `jmp`, `tail.`, `cpblk`/`initblk`, unmanaged pointers, pinned locals | 0 | no unsafe-code lowering needed |
| Exception **filter** and **fault** clauses | 0 | `catch` + `finally` only (89 catch and 118 finally clauses in 116 methods, 316 `leave`s) |
| Generic types/methods defined by the game, generic virtual methods | 0 | all generics are framework instantiations, known at compile time |
| `constrained.` prefixes | 87 | every one is `IDisposable::Dispose` on a struct enumerator (`foreach` over `List<T>`/`Dictionary<K,V>`) |
| `volatile.` prefixes | 96 | all on `ldsfld`/`stsfld`; to be lowered with PPU memory barriers |
| `switch` | 648 | C `switch` |
| Static constructors / finalizers / P/Invoke | 22 / 0 / 0 | |
| Threading API sites | 85 | `Monitor.Enter`/`Exit` 29 each, 5 threads, and `Thread.SetProcessorAffinity` 4, which pins work to Xenon hardware threads |
| Reflection API sites | 5 | `Assembly.GetType`, `Type.GetMethod`, `MethodBase.Invoke`... to be resolved at compile time |
| `RuntimeHelpers.InitializeArray` | 7 | field RVA blobs (1,180 bytes) to become C initializers |

Almost all of the drawing goes through `SpriteBatch`. For example, the overload
`Draw(Texture2D, Vector2, Rectangle?, Color, float, Vector2, float, SpriteEffects, float)` alone
appears at 169 call sites, and `Vector2`/`Vector3` account for about 13,000 sites.

## 5. Stage 3: cil2c, CIL to C

*Implemented. The compiler, runtime and corlib are specified in
[docs/COMPILER.md](docs/COMPILER.md); building and booting the whole game is in
[docs/BOOT.md](docs/BOOT.md).*

- **Whole-program compilation.** The game, `runtime/corlib` (a from-scratch C# BCL subset built
  with `NoStdLib`) and the XNA subset are compiled together from the entry point. Every
  generic instantiation is known at compile time, so value-type instantiations get their own C
  code, unreachable methods are dropped and single-target virtual calls become direct calls.
- **Binding by name.** Type references resolve by namespace and name, not by assembly identity,
  so the game's references to `mscorlib 2.0.5.0` and `Microsoft.Xna.Framework 4.0.0.0` bind to
  the replacements without modifying the shipped binary.
- **Portable, endian-neutral C.** The same output builds with MSVC for a fast test loop on PC
  and with `ppu-gcc` for the PS3: big-endian, 64-bit pointers, `__PPU__`.
- **Runtime.** Objects carry a type-pointer header and use cil2c-generated vtables and interface
  maps. The GC is a non-moving mark-sweep, precise on the heap from per-type GC maps and
  conservative on stacks. Exceptions use `setjmp`/`longjmp` per protected region with
  `leave`-driven `finally` execution. lv2 has no signals, so threads use `sys_ppu_thread`,
  `sys_mutex` and `sys_cond`, with stop-the-world at compiler-placed safepoints.

## 6. Stage 4: converting Xbox 360 content for the RSX

The Python package in [`content/`](content) reads the 360 formats, converts them to
PC (D3D9) layout and then to RSX layout. Full specification:
[docs/CONTENT.md](docs/CONTENT.md).

### 6.1 XNB and LZX

The XNB header is `"XNB"`, a platform byte (`x` = Xbox 360), version 5, flags (`0x01` HiDef,
`0x80` LZX) and the file size as u32 LE. When the file is compressed, the decompressed size
follows. 501 of the 502 files are LZX-compressed (flags `0x81`). The payload uses XMemCompress
framing, whose two framing fields are **big-endian**:

```
hi, lo = u8, u8
hi == 0xFF:  frame_size = lo << 8 | u8,  block_size = u16 BE    (5-byte header)
else:        frame_size = 0x8000,        block_size = hi << 8 | lo
```

The LZX stream inside uses a 64 KiB window (32 position slots, a 512-symbol main tree, a
249-symbol length tree and an 8-symbol aligned tree) and is read as 16-bit LE words MSB-first.
The decoder state carries over between frames.

The important endianness rule on the 360: the XNB header, the type-reader table and every
primitive written by the standard type writers are little-endian, exactly as on PC. **Only the
opaque GPU blobs are big-endian**: Texture2D level data and effect bytecode.

### 6.2 Textures: Xenos to D3D9

The game's 487 textures are Dxt5 (457), Dxt1 (25), Dxt3 (2, the SpriteFont pages) and Color (3).
The level data is stored *linear* in Xenos element byte order. Every level is exactly
`ceil(w/bw) * ceil(h/bw) * bytes_per_block` long, so none needs the 32×32 tile padding. The
swap that restores the D3D9 byte order is `8in16` (`AB CD -> BA DC`) for DXT and 16-bit
formats and `8in32` (`ABCD -> DCBA`) for 32-bit formats. Negative controls in the tests show
the wrong swap, or untiling, does not match the PC pixels.

Tiled surfaces are still supported and tested. The converter implements the XDK's
`XGAddress2DTiledOffset`:

```python
aligned_width = (width + 31) & ~31
log_bpp = (pitch >> 2) + ((pitch >> 1) >> (pitch >> 2))
macro  = ((x >> 5) + (y >> 5) * (aligned_width >> 5)) << (log_bpp + 7)
micro  = ((x & 7) + ((y & 6) << 2)) << log_bpp
offset = macro + ((micro & ~15) << 1) + (micro & 15) + ((y & 8) << (3 + log_bpp)) + ((y & 1) << 4)
index  = (((offset & ~511) << 3) + ((offset & 448) << 2) + (offset & 63)
          + ((y & 16) << 7) + (((((y & 8) >> 2) + (x >> 3)) & 3) << 6)) >> log_bpp
```

It is cross-checked against Xenia's two-part formulation for pitches 1 to 16. The offsets of a
64×64 surface are verified to be a permutation.

### 6.3 D3D9 to RSX (`.rsxt`)

| XNA `SurfaceFormat` | `CELL_GCM_TEXTURE_*` | Bytes in RSX memory |
| --- | --- | --- |
| Color | `A8R8G8B8` (`0x85`) | A, R, G, B |
| Dxt1 / Dxt3 / Dxt5 | `COMPRESSED_DXT1` / `DXT23` / `DXT45` (`0x86` / `0x87` / `0x88`) | D3D9 blocks unchanged |
| Bgr565 / Bgra5551 / Bgra4444 | `R5G6B5` / `A1R5G5B5` / `A4R4G4B4` | 16-bit words big-endian |
| Alpha8 | `B8` (`0x81`) + alpha remap | |

Uncompressed power-of-two textures are **swizzled**: the element index interleaves the bits
x0 y0 x1 y1 … while both coordinates still have bits, then appends the rest of the larger one.
Everything else is linear (`CELL_GCM_TEXTURE_LN` = `0x20`), with the level-0 pitch shared by the
whole mip chain. The remap word is identity, `0xAAE4`. Each `.rsxt` file has a 32-byte
big-endian header (`RSXT`, GCM format, mip count, flags for swizzle and premultiplied alpha,
width, height, pitch, remap, size, source format), so the PPU can hand the data to the RSX
without parsing anything. This game produces 484 linear DXT textures, 2 swizzled Color
textures and 1 linear Color texture.

### 6.4 Verification against the PC build

The Steam PC release of the game (an FNA port of the same content) is the reference. Every 360
texture is decoded and compared pixel by pixel with the PC build's texture:

- **482 / 487 pixel-identical**, 686,367,377 pixels compared over the 485 same-size textures.
- All 487 `.rsxt` files convert back byte-exact, every mip level included.
- The 5 differences are content, not decoding: two sprite sheets are taller on PC
  (`attribs`, `text`), two pieces of art were retouched (`shipin`, `standrex`), and the PC
  reference image of the Japanese font page appears corrupt. At the PC build's own glyph
  rectangles, the 360 decode shows correct glyphs.

### 6.5 Effects and Xenos microcode

Each Effect XNB wraps a D3D effect behind a `0xBCF00BCF` header. The effect body is fx_2_0
(`0xFEFF0901`, big-endian on 360). The same parser reads the PC build's little-endian `.cso`
files, choosing by the byte order of the signature. It extracts parameters, techniques,
passes and the `CTAB` constant tables, then the embedded **Xenos shader microcode**.
`content/ucode.py` is a Xenos microcode disassembler for control-flow, ALU (vector + scalar
co-issue) and fetch instructions, following the encoding Xenia documents. All 15 effects parse
and disassemble. Next: translating them into RSX (NV40-class) fragment programs.

### 6.6 XACT audio

The 4 `.xwb` wave banks and 4 `.xsb` sound banks are big-endian XACT. Cue names are mapped to
waves and cross-checked against the PC build. All 655 waves are **XMA**, the Xbox 360's WMA
Pro-derived codec. [`content/audio_banks.py`](content/audio_banks.py) wraps each wave's XMA2
packets in a RIFF header and has FFmpeg's `xma2` decoder re-encode them as IMA ADPCM, then
writes the banks as `.cmwb` (waves, in memory or streamed), `.cmsb` (cues, sounds, events)
and `.cmgs` (categories, variables, RPC curves). At run time
[`xna/native/audio`](xna/native/audio) implements XACT's cue logic and a 64-voice software
mixer that resamples to 48 kHz and outputs through `libaudio` on the PS3. On the console it
mixes a 5.33 ms block in about 0.2 ms.

## 7. Stage 5: the PS3 side

### 7.1 Toolchain

| Part | Version |
| --- | --- |
| PPU compiler | `powerpc64-ps3-elf-gcc` 13.2.0, flags `-O2 -mcpu=cell -mhard-float -fmodulo-sched` |
| SPU compiler | `spu-gcc` (same build) |
| C library | newlib with PSL1GHT's lv2 syscall layer |
| SDK | PSL1GHT: `librsx`, `libgcm_sys`, `libio`, `libsysutil`, `liblv2`, `libaudio` |
| Shaders | `cgcomp` (Cg to RSX vertex/fragment microcode) with NVIDIA's `libCg.so` 3.1 |
| Packaging | `sprxlinker`, `make_self`, `fself`, `make_self_npdrm`, `sfo`, `pkg` |

The development PC has hardware virtualization disabled, so Docker/WSL2 cannot run. Instead,
[`ps3/toolchain/install-toolchain.sh`](ps3/toolchain/install-toolchain.sh) pulls the single layer
of the `hldtux/ps3dev` image that contains `/usr/local/ps3dev` straight from the Docker Hub
registry API, with the digest pinned and checked by SHA-256. It installs that layer into a
**WSL1** distro, which needs no virtualization. Builds run with `ps3/build.ps1`, which wraps
`ps3/build.sh`.

### 7.2 RSX bring-up (`ps3/hello_rsx`)

A minimal GCM program checks every link of the graphics path that the XNA backend will use:

1. `rsxInit(&ctx, 1 MB command buffer, 32 MB I/O, host)`, then `videoConfigure` (XRGB,
   1280×720, pitch 5120) and `gcmSetFlipMode(GCM_FLIP_VSYNC)`.
2. Colour buffers and a Z24S8 buffer from `rsxMemalign` in RSX local memory, registered
   with `gcmSetDisplayBuffer`.
3. Cg programs compiled by `cgcomp`. `rsxLoadVertexProgram` uploads the vertex program
   through the command buffer. The fragment ucode is copied into local memory and bound with
   `rsxLoadFragmentProgramLocation`.
4. A 64×64 `A8R8G8B8 | LN` texture through `rsxLoadTexture`/`rsxTextureControl`/`rsxTextureFilter`.
5. Vertices in main memory mapped with `gcmMapMainMemory`, bound with
   `rsxBindVertexArrayAttrib(..., GCM_LOCATION_CELL)` and drawn with
   `rsxDrawVertexArray(GCM_TYPE_QUADS, 0, 4)`.
6. Flip with `gcmSetFlip`, `rsxFlushBuffer` and `gcmSetWaitFlip`. The CPU waits for the GPU
   with `rsxSetWriteBackendLabel` and polls `gcmGetLabelAddress`.

Result in RPCS3: **60 FPS for 23,326 frames**. A frame read back on the PPU matched the
expected colours, and the DualShock CROSS / CIRCLE / START handlers fired.

### 7.3 Memory map (from the running program)

| What | CPU address | RSX side |
| --- | --- | --- |
| I/O area incl. command buffer | `0x40100000` (32 MB) | I/O offsets `0x00000000`–`0x01FFFFFF`, `GCM_LOCATION_CELL` |
| Dynamic vertex block | `0x42200000` (1 MB) | I/O offset `0x02000000` |
| Colour buffers, depth, textures, fragment programs | `0xC…` (RSX local, mapped at `0xC0000000`) | `GCM_LOCATION_RSX` |

The 256 MB of RSX local memory will hold the game's textures and render targets. Main memory
holds what the PPU rewrites every frame.

Two pitfalls were found and documented in [docs/PS3-BUILD.md](docs/PS3-BUILD.md). First, only
the `sprxlinker`-processed ELF has working import stubs. Second, patching fragment-program
constants per frame (`rsxSetFragmentProgramParameter`) desynchronised the RSX FIFO in RPCS3, so
per-draw values travel through vertex-program constants instead.

### 7.4 Runtime portability

`ps3\build.ps1 -Action runtime-check` compiles every `runtime/**/*.c` with `ppu-gcc`. The toolchain
defines `__PPU__`, `__powerpc64__`, `__BIG_ENDIAN__` and `__LP64__`. The runtime is written
against those, so pointer size and byte order are never assumed.

## 8. Roadmap

| # | Milestone | State |
| --- | --- | --- |
| M0 | Package extraction, CIL analysis | ✅ done |
| M1 | Content converter (textures, fonts, effect containers, XACT banks) | ✅ done, including shader translation and XMA decoding |
| M2 | PS3 toolchain and RSX bring-up in RPCS3 | ✅ done |
| M3 | cil2c + runtime: test suite matches real .NET output on PC | ✅ done (38/38) |
| M4 | First managed code on the PS3: a cil2c-compiled program printing to the lv2 TTY | ✅ done: the whole game runs as a PS3 program |
| M5 | XNA layer: SpriteBatch/Texture2D/RenderTarget2D on GCM, XACT on `libaudio`, GamePad on `ioPad` | ✅ graphics (incl. the translated effects), content, input, storage, offline gamer services and audio done |
| M6 | Charlie Murder boots on PC through cil2c (replacement BCL + XNA) | ✅ done: menus and the first level at 60 fps |
| M7 | Charlie Murder boots in RPCS3 | ✅ done: menus and the first level (interpreter PPU) |
| M8 | Charlie Murder on a real PS3 (CFW/HEN) | ✅ done: played for 15.7 minutes with sound at 56.9 fps average ([benchmarks](docs/BENCHMARKS.md#real-ps3)) |

Next: find and fix the stretch where the console drops to 30 fps, real PPU threads with a
thread-safe collector, a frame-by-frame comparison of the effects with the PC build, PS3 button
prompts, and installing the builder's `.pkg` on hardware. Details in
[docs/BOOT.md](docs/BOOT.md#gaps-and-next-steps).

## 9. Building and reproducing

You need your own Charlie Murder XBLA package, a XEX2 unpacker, Python 3.11+, the .NET 9 SDK and,
for PS3 builds, a WSL1 distro.

```powershell
# 1. Extract the package and carve the CIL assembly (the work dir must be outside the repo)
python tools\extract_package.py "<package>" D:\cm360-work --xexunpack <unpacker>

# 2. Measure the CIL
dotnet run -c Release --project tools\cilsurface -- D:\cm360-work\managed\game.exe --md out.md

# 3. Convert the content and verify it
python tools\convert_content.py --help
$env:CM360_CONTENT = "D:\cm360-work\game\Content"
python -m unittest discover -s tests\content -v

# 4. PS3 toolchain (once, as root in the WSL1 distro), then build and boot in RPCS3
wsl -d Arch -u root -- bash ps3/toolchain/install-toolchain.sh
.\ps3\build.ps1 -Run

# 5. The game: cil2c over game.exe, the PC build (MSVC) and its title folder, a run
.\tools\build_game.ps1
.\tools\build_game.ps1 -Stage run -Shots 1150 -ExitFrame 1800

# 6. The game for the PS3: ppu-gcc build, install into RPCS3's dev_hdd0, boot
.\ps3\build_game.ps1
.\ps3\build_game.ps1 -Stage run
```

The game build needs Visual Studio's C++ tools for the PC program; the generated C and all
build output stay outside the repository ([docs/BOOT.md](docs/BOOT.md)).

## 10. Repository layout

| Path | Contents |
| --- | --- |
| [`tools/`](tools) | STFS extractor, package pipeline, `cilsurface` (CIL census), content CLI |
| [`compiler/`](compiler) | cil2c, the CIL to C compiler (C#, `System.Reflection.Metadata`) |
| [`runtime/`](runtime) | C runtime (GC, exceptions, type info, files, platform layer) |
| [`bcl/`](bcl) | `corlib/`: the C# BCL subset (incl. threads, `ResourceManager`, the reflection the game uses) |
| [`content/`](content) | Xbox 360 XNB / LZX / Xenos / XACT converter and `.rsxt` writer |
| [`xna/`](xna) | `Xna/`: the XNA 4.0 replacement in C#; `native/`: its C side (`xna_native.c`), the cmgfx RSX backend (`rsx/`) and its OpenGL twin (`pc/`) |
| [`web/`](web/README.md) | The game in a web browser: Emscripten build, WebGL 2 backend, page and local server, and the scripts for a website, with online play |
| [`ps3/`](ps3) | PSL1GHT build scripts, toolchain installer, `hello_rsx`, `rsx2d-test`, the game's PS3 build (`charlie/`, `build_game.ps1`), RPCS3 configs |
| [`tests/`](tests) | Test suites (content: 35 tests, run against the real game data when present) |
| [`docs/`](docs) | [ANALYSIS](docs/ANALYSIS.md) · [ARCHITECTURE](docs/ARCHITECTURE.md) · [API-SURFACE](docs/API-SURFACE.md) · [CONTENT](docs/CONTENT.md) · [PS3-BUILD](docs/PS3-BUILD.md) · [COMPILER](docs/COMPILER.md) · [RSX-BACKEND](docs/RSX-BACKEND.md) · [BOOT](docs/BOOT.md) |

## 11. Scope, legal and credits

This repository contains **no game code, no game data, no keys and no Microsoft runtime
files**, and the extractor refuses to write into it. Using it requires your own copy of the
game. Documentation names Microsoft and Sony API identifiers and file-format fields only.
The game's own classes appear as placeholders.

_Charlie Murder_ is © Ska Studios. This is an unofficial fan project. It is not affiliated
with or endorsed by Ska Studios, Microsoft or Sony.

Prior art this builds on: [Xenia](https://github.com/xenia-project/xenia) (Xenos formats and
microcode documentation), [libmspack](https://www.cabextract.org.uk/libmspack/) (LZX),
[PSL1GHT](https://github.com/ps3dev/PSL1GHT) and [ps3toolchain](https://github.com/ps3dev/ps3toolchain),
[RPCS3](https://rpcs3.net) (testing), and Wine's `d3dx9` effect parser (field naming).
