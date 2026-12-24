# Booting the game

How `game.exe` becomes a running program on the PC and on the PS3 (in RPCS3), what each
piece does, and what the runs showed. Everything below was built and run on 2026-12-13 on
the development PC (12 logical CPUs, Intel Iris Xe, RPCS3 v0.0.42-19984 with firmware 4.93).
Since then the game has also run on a real PS3 (PS3HEN 4.93) with sound: see
[BENCHMARKS.md](BENCHMARKS.md#real-ps3).

## Status

| Milestone | State | Evidence |
| --- | --- | --- |
| M1 XNA layer (`xna/Xna`) | done for everything the game references | the game links with no unresolved reference (below) |
| M2 link | done | 178/178 TypeRefs, 747/747 MemberRef rows, 24,437/24,437 IL sites bound; 8,985 methods compiled to C |
| M3 PC boot | done | logos, title screen, menus, character select and the first level, 60 fps (`/O2`) |
| M4 PS3 boot | done in RPCS3 | the same sequence through to gameplay, 60 fps reported by the game and by RPCS3 |

The game's 12 pixel shaders run as translated programs on both backends (Cg compiled by
`cgcomp` on the RSX, GLSL on the PC; [Effects](#effects)). What is missing for a faithful
game: sound (the XACT layer is silent), the worker threads run synchronously, and Xbox LIVE
leaderboards and invitations are stubs. See [Gaps](#gaps-and-next-steps).

## Pipeline

```mermaid
flowchart LR
  EXE["game.exe (CIL)"] --> C2C["cil2c --split 24"]
  COR["bcl/corlib<br/>Cil2C.Corlib.dll"] --> C2C
  XNA["xna/Xna<br/>Cil2C.Xna.dll"] --> C2C
  C2C --> GEN["game.h, game_data.c,<br/>game_00..23.c (34 MB)"]
  GEN --> MSVC["MSVC /MP<br/>+ runtime/ + xna/native<br/>+ cmgfx OpenGL"]
  GEN --> GCC["ppu-gcc -O1 -j12<br/>+ runtime/ + xna/native<br/>+ cmgfx RSX"]
  MSVC --> PCEXE["charlie.exe"]
  GCC --> EBOOT["EBOOT.BIN (NPDRM)<br/>+ PARAM.SFO"]
  PKG["extracted package"] --> TITLE["title folder:<br/>game data files,<br/>*.resources,<br/>Content/ (converted)"]
  CONV["tools/convert_content.py"] --> TITLE
  TITLE --> PCEXE
  TITLE --> EBOOT
```

| Step | Command | Output (outside the repository) |
| --- | --- | --- |
| Managed parts | `.\tools\build_game.ps1 -Stage managed` | `boot\cil2c` (compiler), `boot\bin` (corlib + XNA layer) |
| CIL to C | `.\tools\build_game.ps1 -Stage c` | `boot\gen\game.h`, `game_data.c`, `game_00.c` ... `game_23.c` |
| PC program | `.\tools\build_game.ps1 -Stage pc` (`-DebugC` for `/Od /Zi`) | `boot\pc\charlie.exe` |
| Title folder | `.\tools\build_game.ps1 -Stage title` | `boot\title` (data files + `Content` junction to the converter output) |
| Run on the PC | `.\tools\build_game.ps1 -Stage run [-Shots ...] [-ExitFrame N] [-PadInput ...]` | `boot\pc\run.log`, `boot\title\shots\*.bmp` |
| PS3 build + install | `.\ps3\build_game.ps1` | `boot\ps3\EBOOT.BIN`, `charlie.elf`, `charlie.debug.elf`, `PARAM.SFO`; installed to `rpcs3\dev_hdd0\game\CMUR00001` |
| Boot in RPCS3 | `.\ps3\build_game.ps1 -Stage run` | `USRDIR\cm_log.txt`, `USRDIR\shots\*.bmp`, RPCS3's `log\TTY.log` |
| Window capture | `.\tools\capture_window.ps1 -Out x.png` | PNG of the RPCS3 window (PrintWindow) |

`boot` is `..\cm360-work\boot` by default. Measured times on this PC: cil2c 3 to 5.5 s for the
whole game; MSVC `/O2 /MP` 61 s; PS3 build from clean 101 s (`ppu-gcc -O1`, 12 jobs, 25
generated C files, 30.7 MB without the header).

### The title folder

XNA titles open their files relative to the title folder, and the game does too
(`File.Open("gfx/master.zcm")`, `ContentManager` with `RootDirectory = "Content"`,
`ResourceManager.CreateFileBasedResourceManager("CharlieText", TitleLocation.Path)`). The
runtime resolves every relative path against one root (`runtime/cil_io.c`): on the PC the
`CIL2C_ROOT` environment variable or the current folder, on the PS3 the folder of `argv[0]`
(`/dev_hdd0/game/CMUR00001/USRDIR`, the fallback when `argv[0]` is not a path).

```
<title>/
  CharlieText.resources, CharlieText.<lang>.resources   localized strings
  character/ clothes/ draw/ food/ gfx/ loading/ map/     the game's own data files (.zsx, .zcm, .zax, ...)
  monster/ scene/ smashable/ weapons/ worldmap/
  Content/                                              tools/convert_content.py output: *.rsxt, fonts/*.font.json,
                                                        fx/*.fx.json, sfx/*.bank.json, SpriteFont1_JPN.*
  save/                                                 created by the Storage layer
  shots/, cm_log.txt, cm_autotest.txt                    automation (below)
```

## The XNA layer (`xna/Xna`)

C# compiled without any framework reference (like the corlib), with the namespaces, type
names and member signatures the game references ([API-SURFACE.md](API-SURFACE.md)). cil2c
binds the game's references to it by name; the assembly names (`Microsoft.Xna.Framework.*`)
do not matter. Native work goes through `[RuntimeImport]` to `xna/native/xna_native.c`.

| File | Contents |
| --- | --- |
| `Math.cs` | `Vector2/3/4`, `Matrix` (`CreateLookAt`, `CreatePerspectiveFieldOfView`, ...), `Point`, `Rectangle`, `Color`, `MathHelper`, `PlayerIndex`. The operations follow XNA 4.0 step by step: vector / scalar multiplies by the reciprocal, `Color(float, ...)` rounds with `Math.Round` after clamping, `Viewport.Project` divides only outside an epsilon of 1. |
| `Game.cs` | `Game` (fixed time step: 1/60 s updates, up to 4 catch-up updates per frame, then one draw and a present), `GameTime`, `GameComponent(Collection)`, `GameServiceContainer`, `GraphicsDeviceManager` (one 1280x720 back buffer, created in `Run` before `Initialize` as XNA does), `TitleLocation`. |
| `Graphics.cs` | `GraphicsDevice`, `Texture2D`, `RenderTarget2D`, `BlendState`/`SamplerState`/`DepthStencilState`/`RasterizerState` with XNA's preset fields, `Viewport`, `TextureCollection`, `Effect` + parameters, `SpriteBatch` (all `Draw`/`DrawString` overloads; sprites go to `cmgfx_sprite_draw` in call order, which is what `SpriteSortMode.Deferred` means, the only mode the game uses), `SpriteFont` (XNA 4.0's measuring and glyph placement with kerning, cropping and the default character). |
| `Content.cs` | `ContentManager.Load<T>` for `Texture2D` (`.rsxt`), `SpriteFont` (`.font.json` + `.rsxt`) and `Effect`; caching and `Unload`. The reader is chosen per instantiation through a generic static field, because cil2c has no `typeof(T)` comparisons or generic virtual methods (`Load<T>` is not virtual here). |
| `Input.cs` | `GamePad`, `GamePadState` and friends with XNA's `Buttons` values; dead zones (`IndependentAxes`, XInput's thresholds) and the trigger threshold are applied as XNA does. |
| `Audio.cs` | Silent XACT: `AudioEngine`, `SoundBank`, `WaveBank`, `Cue`, `AudioCategory`. A played cue reports `IsPlaying` for 120 `AudioEngine.Update` calls (about 2 s) and then stops, so code that waits for a cue keeps going. |
| `GamerServices.cs` | One local profile, "Player", signed in on `PlayerIndex.One` and allowed to play online (the name comes from `<title>/player_name.txt`); `Guide` never visible; full version (not trial); leaderboards empty; achievements logged. |
| `Net.cs`, `NetworkSession.cs`, `NetTransport.cs`, `NetRules.cs` | Multiplayer sessions over the local network ([NETPLAY.md](NETPLAY.md)). |
| `Storage.cs` | One storage device; a container is a folder under `<title>/save`. |

### Native side (`xna/native`)

* `xna_native.c` (both targets): cmgfx calls, `.rsxt` loading straight from the file
  (`xna_tex_load_file`), effect programs (`<asset>.fpo` on the RSX, `<asset>.glsl` on the PC;
  without one the default sprite program is used), pads, timing, the title folder, and test
  automation.
* Pads. PS3: `ioPadGetInfo`/`ioPadGetData` once per frame (lv2 only reports changes), the
  DualShock 3 mapped to the 360 layout (Cross = A, Circle = B, Square = X, Triangle = Y,
  L1/R1 = shoulders, L2/R2 = triggers, Select = Back, analog sticks with Y inverted). PC:
  XInput if present; the keyboard is pad 1 (Enter = Start, Z/Space = A, X = B, C = X, V = Y,
  arrows = left stick and D-pad, Q/E = shoulders, 1/3 = triggers, Esc = Back).
* `pc/crash_pc.c`: on a fatal exception, prints the faulting address and a symbolised stack
  (DbgHelp). This is how the first crash below was found.

### Automation

`<title>/cm_autotest.txt` (both targets) or, on the PC, `CM_SHOTS`, `CM_EXIT`, `CM_INPUT`,
`CM_LOG_EVERY`:

```
shots=1150,1350,2100        frames whose presented image is saved as shots/shot_NNNNN.bmp
exit=2400                   leave the game loop after that frame
log_every=60                frame number and frame rate in the log
input=1200-1205:START;1300-1305:A;1400-1405:A+LEFT    buttons held on pad 1 during frame ranges
```

Screenshots are read back from the presented frame (`cmgfx_read_front`); in RPCS3 this needs
`Write Color Buffers` (set in `ps3/rpcs3-game.yml`). On the PS3 the log is also written to
`USRDIR/cm_log.txt`, opened and closed for every write so it can be read while RPCS3 runs.

## Effects

The game loads 11 effects in `LoadContent` and `worldmap` in its loader, 12 in all (`agua`, `bloom`,
`bloomtint`, `burst`, `burstblast`, `main`, `motionblur`, `solid`, `tint`, `toast`, `tshirt`,
`worldmap`; the package also has `floor`, `thresh` and `main.old`). `tools/build_effects.py` turns each one into what the XNA
layer loads, next to the converter's output (`Content/fx/`, outside the repository):

```
python tools\build_effects.py --game <extracted>\Content --out <converter output> --cgcomp
```

| File | What |
| --- | --- |
| `<name>.fcg` | Cg from `content/xenos2cg.py` (the Xenos microcode lowered instruction by instruction) |
| `<name>.fpo` | the Cg compiled by PSL1GHT's `cgcomp` in WSL (`-Wcg,-nofastprecision`): the RSX program |
| `<name>.glsl` | the same program as GLSL 1.20 for the PC backend (type names, `texture2D`, `fract`, component-wise compare-and-select as `mix(..., greaterThan(...))`) |
| `<name>.params` | `map <parameter> <element> <constant>` and `default <constant> x y z w` lines: which Xenos register (`c0`...) holds which effect parameter, and the effect file's initial values |

`ContentManager.Load<Effect>` loads the program for the backend and applies the defaults;
`EffectParameter.SetValue(float)` writes `(v, 0, 0, 0)` into the parameter's register, which
cmgfx patches into the program (RSX) or sets as a uniform (PC). The translated programs read
`TEXCOORD0` from the sprite vertex program and the sprite texture on unit 0, as XNA's
SpriteBatch does; `motionblur` and `worldmap` also read unit 1 (`GraphicsDevice.Textures[1]`).
14 of the 15 effects translate (`main.old`, unused by the game, has runtime loop counts) and
all 14 compile with `cgcomp`; on the PC the 12 the game loads compile as GLSL.
The PKG builder (`builder/build-pkg.ps1`) runs the tool for every target; copies that an older one made lack the programs.

TTY lines of the RPCS3 run with the effects:

```
xna: effect /dev_hdd0/game/CMUR00001/USRDIR/Content/fx/bloom.fpo -> loaded (0)
xna: effect /dev_hdd0/game/CMUR00001/USRDIR/Content/fx/motionblur.fpo -> loaded (0)
...
xna: effect /dev_hdd0/game/CMUR00001/USRDIR/Content/fx/main.fpo -> loaded (0)
...
xna: frame 2100, 59.8 fps
xna: automation: exit after frame 2100
```

With them the menus get the game's dark red grading and vignette (the PC and RPCS3 captures
of the main menu agree), and on the PC the boss introduction shows the radial `burst` blur
(the RPCS3 run reaches that point about 100 frames later than the capture frame).
## What had to change in cil2c, the corlib and the runtime

Found by compiling and running the real game (the 38 differential tests still pass:
`python tests/cil2c/run_tests.py`, 38/38 on 2026-12-13 after these changes).

| Problem | Fix |
| --- | --- |
| `typeof(Vector2)` (`ldtoken <type>`) in the game's resource accessor | `ldtoken` of a type pushes a `RuntimeTypeHandle` holding the type descriptor; `Type.GetTypeFromHandle` names it |
| Reflection: `typeof(Vector2).Assembly.GetType("Microsoft.Xna.Framework.TitleLocation").GetMethod("get_Path").Invoke(null, null)` | minimal `Type`/`Assembly`/`MethodInfo`; `Invoke` calls static members registered with `Cil2C.Runtime.ReflectionTable` (the XNA layer registers `TitleLocation.get_Path`) |
| `ResourceManager.GetString` (1,258 sites) | file-based `ResourceManager` reading the `.resources` format (versions 1 and 2, string resources) |
| `System.Threading.Thread` (loader, background texture loading, saves, leaderboard writes) | `Thread.Start` runs the thread body to completion on the caller's thread; `Monitor` stays a no-op. The loader therefore loads everything inside one `Update` (the logo sequence keeps its timing because it is driven by elapsed time). |
| `ContentManager.Load<T>` is a generic virtual method | not virtual in the replacement (the game never overrides it) |
| Crash in the collector, `Dictionary<int, AudioCategory>` entries traced at offset 0 | **MSVC evaluates `offsetof(T, a.b)` with a nested member designator to 0 in a static initializer** (C mode, `/Od` and `/O2`). The GC maps of derived classes and embedded structs are now sums of single-level `offsetof` terms. |
| One 34 MB C file | `cil2c --split N`: a header, a data file and N method files with external linkage; MSVC `/MP` and `make -j` compile them in parallel |
| PS3: no current directory, TTY not visible | `argv[0]` recorded by the generated `main` (`cil_platform_set_args`), root folder in `cil_io`, run log file |
| Diagnostics | `Exception.ToString()` prints inner exceptions (the `TypeInitializationException` above hid a `NullReferenceException`); the GC aborts with the type name when a reference field is misaligned |

## Results

### PC (MSVC `/O2`, OpenGL 4.6 on Intel Iris Xe)

```
xna: title folder "<work>\boot\title/"
xna: automation: 2 screenshot frames, exit at 2400, 6 input ranges
cmgfx-pc: OpenGL 4.6.0 - Build 32.0.101.7085, Intel(R) Iris(R) Xe Graphics
cmgfx-pc: init: window 1280x720, back buffer 1280x720 (framebuffer object)
xna: cmgfx_init_default(1280, 720, vsync 1) -> 0
xna: Game.Run: Initialize
xna: Game.Run: entering the game loop
xna: frame 600, 59.6 fps
xna: frame 900, 60.0 fps
xna: pad 0 buttons 0x0010 at frame 1200          <- START on the title screen
xna: pad 0 buttons 0x1000 at frame 1300          <- A: Local Game
xna: frame 1500, 49.7 fps                        <- loading the first level
xna: frame 1800, 59.6 fps
xna: frame 2100, 60.0 fps
xna: frame 2400, 60.0 fps
xna: automation: exit after frame 2400
xna: Game.Run: exit after 2401 frames
```

The sequence the screenshots show: Ska Studios logo, Team Renegade Radio, ESRB rating,
autosave notice, title screen ("Press Start!"), main menu (Local Game / Xbox LIVE Match /
Achievements), the "Offline Warning" message, character select with Charlie joined, and the
first level with Charlie and the first enemy.

### PS3 in RPCS3 (interpreter PPU, Vulkan)

`ps3/build_game.ps1` makes the NPDRM `EBOOT.BIN` and `PARAM.SFO` the way PSL1GHT's `pkg`
rule does and installs `dev_hdd0/game/CMUR00001`. RPCS3 boots it with
`--no-gui --config ps3/rpcs3-game.yml`. `TTY.log` of the gameplay run:

```
xna: title folder "/dev_hdd0/game/CMUR00001/USRDIR/"
xna: automation settings from /dev_hdd0/game/CMUR00001/USRDIR/cm_autotest.txt
xna: automation: 8 screenshot frames, exit at 2400, 6 input ranges
cmgfx: command buffer: ring 0x40101000-0x401fffc0 (RSX offset 0x00001000), wraps with 64 KB left
cmgfx: init: display 1280x720, back buffer 1280x720, vertex ring 4096 KB at I/O 0x02000000, program ring 256 KB at local 0x0dedffc0, depth 1280x720
xna: cmgfx_init_default(1280, 720, vsync 1) -> 0
xna: Game.Run: Initialize
xna: Game.Run: entering the game loop
...
xna: pad 0 buttons 0x0010 at frame 1200
xna: pad 0 buttons 0x1000 at frame 1300
...
xna: frame 2400 saved to /dev_hdd0/game/CMUR00001/USRDIR/shots/shot_02400.bmp (1280x720)
xna: automation: exit after frame 2400
xna: Game.Run: exit after 2401 frames
cil2c: exit code 0
```

A run without an exit frame went 9,604 frames (logos, then the title screen) and ended
through `SYSUTIL_EXIT_GAME` when RPCS3 was closed: 929 of its 959 ten-frame samples are at
59 fps or more (minimum 30), and RPCS3's title bar showed `FPS: 60.00`. In the gameplay run
above, made while the PC was compiling and running tests in parallel, the samples range from
23.4 to 60.3 fps. The PPU-side readbacks show the same screens as the PC build through the
first level; `tools/capture_window.ps1` captures of the RPCS3 window show the title screen.

Before the effects were installed, RPCS3 logged errors only for the missing effect programs
(`sys_fs_open ... fx/*.fpo: CELL_ENOENT`) and two host notices (no double-precision shader
floats and no passthrough DMA on this Intel GPU). With the effects there are no RSX errors;
at exit lv2 reports `sys_fs_close` on descriptors 0 to 2 (newlib closing stdio) and the
already existing `shots` folder.

Proof files (screenshots, logs) are kept in `cm360-work\proof\` outside the repository:
`pc_boot_*.png`, `pc_gameplay_*.png`, `pc_gameplay_run.log`, `rpcs3_window_title.png`,
`rpcs3_gameplay_*.png`, `rpcs3_gameplay_TTY.log`, `rpcs3_boot_TTY.log`.

### Longer runs

A scripted session (automation input: START, through the menus with A, then walking right
with an attack every 40 frames until frame 6,000) plays the game's opening on both targets
without a crash: the fight in hell, the boss introduction, Charlie's death and the cutscene,
and the first street level with zombies and the HUD.

| | PC (MSVC `/Od` build) | RPCS3, interpreter PPU | RPCS3, LLVM PPU recompiler |
| --- | --- | --- | --- |
| Frames | 6,001, exit code 0 | 6,001, `cil2c: exit code 0` | 6,001, `cil2c: exit code 0` |
| Frame rate samples (every 300 frames from frame 2,100) | 35.7 to 43.2 fps (debug build) | 20.8 to 49.9 fps | 52.5 to 59.4 fps |
| Log | `proof\pc_long_run.log` | `proof\rpcs3_long_TTY.log` | `proof\rpcs3_llvm_long_TTY.log` |

The PS3 numbers are the emulator on this laptop, not hardware; the drops come with many
enemies on screen. With `ps3/rpcs3-game-llvm.yml` RPCS3 first compiles the executable and the
48 PPU modules it loads (6 to 7 minutes here, shown as "Compiling PPU Modules"; a new
`EBOOT.BIN` is compiled again), then caches them; the same run then stays between 52.5 and
59.4 fps.
### Memory (RPCS3, same session)

Every `log_every` line also reports the collector's heap (live bytes after the last
collection plus what was allocated since) and cmgfx's texture memory in RSX local memory:

```
xna: frame 600, 60.0 fps, managed heap 7.0 MB, 155 textures 153.1 MB in video memory
xna: frame 3600, 60.0 fps, managed heap 12.8 MB, 192 textures 214.3 MB in video memory
xna: frame 6000, 58.0 fps, managed heap 11.0 MB, 193 textures 214.8 MB in video memory
```

The managed heap is small (7 to 16 MB over the session). Video memory is the tight budget:
after the first street level the textures take 214.8 MB of the RSX's 256 MB, next to the
display buffers, depth buffer, render targets and rings.
## Gaps and next steps

1. **Effects.** Compare the translated effects with the PC build of the game frame by frame
   (so far they were checked by eye in the screenshots and by the translator's own simulator
   tests); `main.old` (not loaded by the game) uses runtime loop counts that are not mapped.
2. **Audio.** Done since this page was written: XMA is decoded at build time
   (`content/audio_banks.py`, FFmpeg's `xma2` decoder), and `xna/native/audio` mixes on
   `libaudio` with the XACT cue/category/variable logic.
3. **Threads.** Real `sys_ppu_thread` threads need a thread-safe collector (safepoints,
   per-thread stacks) and real monitors. Synchronous threads have been enough so far; the
   background texture loader would block if it ever ran before the main loader finished.
4. **Real hardware.** Done since this page was written: a 52,238-frame session on a HEN
   console ([BENCHMARKS.md](BENCHMARKS.md#real-ps3)). Still open there: a 90-second stretch
   at 30 fps, and installing the `.pkg` the builder makes.
5. **Video memory.** 214.8 MB of textures in RSX local memory after the first street level
   (above). Since then `cmgfx_memory.c` places a texture that does not fit in main memory
   mapped for the RSX (on the console: 5 textures, 9.6 MB). Still open: releasing groups the
   game unloads.
6. **PC exit.** One PC run hung at process exit (after `Game.Run` returned) while the test
   suite was building in parallel; not reproduced since.
