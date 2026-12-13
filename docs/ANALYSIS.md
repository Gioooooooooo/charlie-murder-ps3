# What is inside the Xbox 360 package

Everything here was measured on the retail XBLA package with `tools/stfs_extract.py`
(every 4 KB block verified against its STFS SHA-1 hash) and the XEX2 unpacker.
No game data is stored in this repository.

## The STFS package

| Field | Value |
| --- | --- |
| Container | `LIVE` STFS, content type `0x000D0000` (Arcade title) |
| Title ID | `58410B83` |
| Package size | 387,907,584 bytes, 94,134 allocated 4 KB blocks |
| Hash tree | "female" layout (one copy of each hash table), top level 2 |
| Files | 983 |

Top level of the extracted package:

| Path | What it is |
| --- | --- |
| `default.xex` | `TitleLauncher.pe`, base `0x82000000`, 161 `xboxkrnl.exe` imports. Boots the .NET runtime. |
| `HostLoader.dll` | Native loader used by the launcher. |
| `game.exe.xex` | `StubBin.dll`, base `0x841E0000`. A native wrapper whose payload is the game's managed assembly. |
| `Runtime/v4.0/` | 29 files: the .NET Compact Framework for Xbox 360 (`RuntimeHost.xex`, `NetCFUserMode.dll`, `mscorlib`, `System*`) and XNA Framework 4.0 for Xbox (`MXF.*.dll.xex`), plus NLS tables. |
| `Content/` | 502 `.xnb` assets in `fonts/`, `fx/`, `gfx/`, plus XACT audio in `sfx/` (1 `.xgs`, 4 `.xsb`, 4 `.xwb`). |
| `character/ map/ monster/ weapons/ food/ clothes/ scene/ smashable/ worldmap/ gfx/ draw/ loading/` | The game's own binary data files (`.zsx`, `.zax`, `.zmx`, ...). |

## The key finding: the game is CIL, not PowerPC

`game.exe.xex` decrypts and decompresses to a 2,293,760-byte image. At offset `0x30000`
inside it sits a second, complete PE image built for x86 (`machine 0x014C`), whose CLI header
points at .NET metadata (`BSJB`, runtime string `v2.0.50727`). Carved out, it is a
1,616,384-byte managed assembly:

```
game, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null
entry point: void Main(string[])
references:
  mscorlib                                2.0.5.0  (7cec85d7bea7798e)  <- .NET Compact Framework profile
  System                                  2.0.5.0
  System.Core                             2.0.5.0
  Microsoft.Xna.Framework                 4.0.0.0  (842cf8be1de50553)
  Microsoft.Xna.Framework.Game            4.0.0.0
  Microsoft.Xna.Framework.Graphics        4.0.0.0
  Microsoft.Xna.Framework.Xact            4.0.0.0
  Microsoft.Xna.Framework.Storage         4.0.0.0
  Microsoft.Xna.Framework.GamerServices   4.0.0.0
  Microsoft.Xna.Framework.Net             4.0.0.0
  Microsoft.Xna.Framework.Xdk             4.0.0.0  <- XBLA-only XDK bindings
```

So on a real Xbox 360 the PowerPC code that runs is Microsoft's runtime: the .NET Compact
Framework JIT turns the game's CIL into PowerPC at run time. That decides the approach:

* **Static recompilation of the XEX (XenonRecomp/ReXGlue style) cannot work here.** It would
  recompile the CLR, and the game's own code only exists as CIL until the JIT runs.
* **The CIL is the real program.** It is platform-neutral, fully typed and complete. Compiled
  ahead of time for the Cell PPU, with replacements for the BCL and XNA, it needs none of
  Microsoft's runtime files at all.

See [ARCHITECTURE.md](ARCHITECTURE.md) for how the port is built on that.
