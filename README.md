# Charlie Murder on PlayStation 3

The Xbox 360 (XBLA) release of **Charlie Murder** by Ska Studios, running natively on a real
PlayStation 3. No emulator and no Microsoft runtime: the game's own code from the Xbox 360
package is compiled ahead of time for the Cell processor and runs on a new XNA layer that
draws with the PS3's RSX GPU.

> **Status: early work in progress.** Nothing boots on a PS3 yet. This README tracks what is
> real and tested, and nothing more.

## Why this is hard, and the trick that makes it possible

On a real Xbox 360 the PowerPC code that runs is not the game. `game.exe.xex` wraps a .NET
assembly, and Microsoft's .NET Compact Framework compiles that assembly into PowerPC code while
the game runs. Static recompilation of the XEX (the XenonRecomp approach used for most Xbox 360
ports) would only recompile Microsoft's runtime, because the game's code does not exist as
PowerPC until the JIT runs.

This port treats the CIL as the program:

1. `tools/` pulls the 1.6 MB managed assembly out of your Xbox 360 package.
2. `compiler/` (cil2c) compiles it, plus replacement base class and XNA libraries, to C.
3. `ppu-gcc` compiles that C for the Cell PPU, linked with a small runtime (GC, exceptions,
   threads) and native RSX, audio and controller backends.
4. `content/` converts the Xbox 360 textures, Xenos shaders and XACT audio into PS3 formats.

Details: [docs/ANALYSIS.md](docs/ANALYSIS.md) (what is in the package) and
[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) (how the port is built).

## Status

| Part | State |
| --- | --- |
| STFS package extractor with SHA-1 block verification | Done, verified on the retail package (983 files) |
| Managed assembly extraction from `game.exe.xex` | Done |
| API surface of the game (what BCL/XNA must provide) | In progress |
| cil2c compiler and runtime | In progress |
| Xbox 360 content converter | In progress |
| PSL1GHT toolchain, RSX test program in RPCS3 | In progress |
| Game boots on PC through cil2c | Not started |
| Game boots in RPCS3 | Not started |
| Game boots on a real PS3 | Not started |

## You need your own copy

This repository contains no game code, game data, keys or Microsoft runtime files, and it never
will. To use it you need your own Charlie Murder XBLA package (title ID `58410B83`) and a
XEX2 unpacker.

```
python tools/extract_package.py "<your package>" <work dir outside this repo> --xexunpack <path to unpacker>
```

## Layout

| Path | Contents |
| --- | --- |
| `tools/` | Package extraction (STFS, XEX payload, managed assembly) |
| `compiler/` | cil2c, the CIL to C compiler |
| `runtime/` | C runtime for PC and PS3 |
| `bcl/` | Replacement base class library (C#) |
| `xna/` | Replacement XNA Framework 4.0 subset (C#) and native backends |
| `content/` | Xbox 360 XNB/XACT converter |
| `ps3/` | PSL1GHT build and packaging |
| `docs/` | Analysis and design notes |

## Credits

Charlie Murder is © Ska Studios. This is an unofficial fan project, not affiliated with or
endorsed by Ska Studios, Microsoft or Sony.
