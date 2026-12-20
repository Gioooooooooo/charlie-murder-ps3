# Benchmarks

Frame rate, memory and audio cost of the PS3 build of Charlie Murder, measured on a real
PS3 and in RPCS3.

| | Real PS3 (hand-played, with sound) | RPCS3, LLVM + Vulkan (scripted, silent) |
| --- | --- | --- |
| Length | 52,238 frames, about 15.7 min | 9,000 frames, 2.5 min |
| Average FPS (median) | **56.9 (59.7)** | 58.6 (60.0) |
| Samples at 59 fps or more | 121 of 173 (70 %) | 247 of 299 (83 %) |
| Worst sample | 29.0 fps | 21.5 fps |
| Audio | 0 underruns, mixing about 196 µs per 5.3 ms block | silent build |
| Details | [below](#real-ps3) | [below](#rpcs3) |

## Real PS3

Charlie Murder running natively on a retail PS3, played by hand from the title screen into
the game. The numbers are the game's own log (`USRDIR/xna_log.txt`, copied off the console
over FTP), so there are no overlay screenshots for this run. Measured on 2026-12-15.

### Setup

| | |
| --- | --- |
| Console | retail PS3 (CEX), system software 4.93 with PS3HEN 3.5.0 and webMAN MOD |
| Output | 1920x1080 display; the game draws a 1280x720 back buffer, which is scaled to it |
| Game build | `EBOOT.BIN` with the audio runtime (`xna/native/audio`, PS3 `libaudio` output), a development build of what was committed in `cabbc00` |
| Install | the `CMUR00001` game folder copied to `/dev_hdd0/game/` over FTP, started from the XMB |
| Input | a DualShock 3, by hand; the automation file only took 2 screenshots and sent no input |
| Audio | 48 kHz stereo, 256-frame blocks (5.33 ms), up to 64 voices; XMA decoded to IMA ADPCM at build time by FFmpeg |

### Results

The game logs one line every 300 frames (about 5 s). Each FPS value is the average over those
300 frames, so short hitches are smoothed out.

| Measurement | Value |
| --- | --- |
| Frames drawn | 52,238 (log samples at frames 600 to 52,200: 173) |
| Average / median FPS | 56.9 / 59.7 |
| 5th / 1st percentile sample | 33.5 / 29.9 fps |
| Samples under 59 / 55 / 45 / 30 fps | 52 / 21 / 12 / 2 of 173 |
| Overall, including loads | 52,200 frames in 940.7 s of mixed audio: 55.5 fps |
| Managed heap | 4.1 MB at the menus, at most 16.5 MB |
| RSX local memory | 208.3 MB of textures at most, out of the 234 MB the game gets; 5 more textures (9.6 MB) placed in main memory |
| Main memory | at least 81 MB of 209 MB still free |
| Audio | 940.7 s mixed, **0 device underruns, 0 stream underruns**, 0 read errors; mixing took 184 to 210 µs per 5.33 ms block (about 3.7 % of one PPU thread) |

* **Most of the session holds 60 fps.** 70 % of the samples are at 59 fps or more, and the
  median is 59.7.
* **One 90-second stretch at 30 fps** (frames 16,200 to 18,900: eight samples at 29.0 to
  30.0, with 33.5 and 37.4 at its edges). A flat 30.0 is what double-buffered vsync gives when frames take a little more than
  16.7 ms: each one then waits for the next refresh. The log does not say which scene this was.
  This stretch is the main thing to optimize on hardware.
* **Other dips** are 11 single samples between 41.1 and 54.3 fps, spread over the session
  (frames 2,100 to 51,600). In the 51,600 sample (41.1 fps) the managed
  heap dropped from 16.4 to 8.3 MB, so a garbage collection ran during it.
* **The game's timing stays correct.** The audio clock ran for 940.7 s with no underruns while
  the game drew 52,200 frames, so the game's fixed 60 Hz time step caught up during slow
  stretches instead of slowing the game down.

![Frame rate on a real PS3 over a 52,238-frame session](benchmarks/ps3_fps.svg)

Raw samples: [`benchmarks/ps3_fps_samples.csv`](benchmarks/ps3_fps_samples.csv) (frame, fps).

## RPCS3

Frame rate and frame time of the same PS3 build running in RPCS3, with RPCS3's performance
overlay in every screenshot. Measured on 2026-12-15, before the audio runtime was added.

> These are emulator numbers on a laptop. RPCS3 translates the Cell's PPU code to x86 with
> LLVM and the RSX's work to Vulkan, so the results say how well this build runs in RPCS3 on
> this PC, not on a console. For the console, see [Real PS3](#real-ps3).

### Test setup

| | |
| --- | --- |
| Host CPU | Intel Core i5-1235U (10 cores / 12 threads, laptop, 15 W class) |
| Host GPU | Intel Iris Xe Graphics (integrated), driver 32.0.101.7085, Vulkan |
| Host RAM | 16 GB (15.7 GB usable) |
| Host OS | Windows 10 Pro 22H2 (build 19045) |
| Emulator | RPCS3 v0.0.42-19984-961c86fb, firmware 4.93 |
| PPU / SPU decoder | Recompiler (LLVM) / Recompiler (LLVM); the game uses no SPU threads |
| Renderer | Vulkan, 1280x720 (resolution scale 100 %), frame limit Auto, async shader recompiler, Write Color Buffers on |
| Config | [`ps3/rpcs3-game-bench.yml`](../ps3/rpcs3-game-bench.yml) (= `rpcs3-game-llvm.yml` + performance overlay at detail level High) |
| Game build | `EBOOT.BIN` installed to `dev_hdd0/game/CMUR00001` on 2026-12-15, a development build newer than the last commit before this page |
| Input | the game's own automation (`USRDIR/cm_autotest.txt`, [BOOT.md](BOOT.md#automation)), no human input |
| Screenshots | `tools/capture_window.ps1` (PrintWindow of the RPCS3 window), cropped to 16:9 and scaled to 1280x720 |

The automation script used for the gameplay run (same input as the 6,000-frame run in
[BOOT.md](BOOT.md#longer-runs): START, through the menus with A, then walking with an attack
pattern; extended to 9,000 frames and a frame rate line every 30 frames):

```
exit=9000
log_every=30
input=1200-1205:START;1300-1305:A;1400-1405:A;1500-1505:A;1600-1605:A;1700-1705:A;1900-60000/130/80:LR;1980-60000/130/50:LL;1900-60000/10/3:X;1903-60000/90/3:Y;1950-60000/300/3:A;2000-60000/240/40:LU;2120-60000/240/40:LD
```

### Results

Frame rates are the game's own `xna: frame N, F fps` log lines (one per 30 frames, i.e. each
value is the average over about 0.5 s), from the TTY output in RPCS3's log. Frame time is
1000 / fps. "Worst" is the lowest 0.5 s sample, not a single frame; the overlay's own
per-frame minimum and 1 % low are in the screenshots.

| Scene | Frames | Game time | Avg FPS | Worst 0.5 s FPS | 5th percentile FPS | Avg frame time | Worst frame time | Samples under 55 fps |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| A. Boot, logos, title screen, menus, character select | 1 - 1,890 | 31.5 s | 59.3 | 21.5 | 58.5 | 16.9 ms | 46.5 ms | 1 of 62 |
| B. Opening level (hell fight, boss intro, cutscene) | 1,891 - 5,490 | 60 s | 59.7 | 40.1 | 58.7 | 16.8 ms | 24.9 ms | 2 of 120 |
| C. First street level, zombies and HUD | 5,491 - 9,000 | 58.5 s | 57.1 | 25.2 | 45.1 | 17.5 ms | 39.7 ms | 26 of 117 |
| Whole run | 1 - 9,000 | 150 s | 58.6 | 21.5 | 48.7 | 17.1 ms | 46.5 ms | 29 of 299 |

* **Scene A** holds 60 fps except for one dip at frame 1,320: the load after "Local Game"
  is picked (the game's content loading runs on the main thread). A second, menu-only run
  (1,900 frames) gave the same picture: average 59.5 fps, one dip to 31.2 fps at the same
  frame.
* **Scene B** stays at 60 fps (overlay: average 59.9 to 60.0, 1 % low 52.9 to 59.8).
* **Scene C** is the heaviest part: from about frame 8,100, with several zombies, blood
  decals and effects on screen, the 0.5 s samples drop to 39 to 50 fps (worst 25.2 fps at
  frame 8,130). The overlay at frame 8,413 shows a 1 % low of 19.6 fps and frame time spikes
  up to 56 ms.
* **Wall clock.** 9,001 frames took 158 s from the first frame to exit, 57.0 fps
  overall, including load stalls.
* **Startup.** With a new `EBOOT.BIN` RPCS3 first compiles the PPU code (about 2 minutes on
  this PC, host CPU at 100 %); with the cache in place the game loop starts 5.6 s after
  launch.
* **Host load.** Windows reported 42 % average total CPU load (8 to 100 %) during gameplay.
  RPCS3's overlay showed the emulated PPU threads at 3 to 6 % and the RSX thread at 1 % of
  the host's capacity, and the guest RSX 6 to 18 % busy, so neither the emulated PPU nor
  the RSX looks saturated; the drops in scene C show up as spikes in the frame time graph.

Raw samples: [`benchmarks/fps_samples.csv`](benchmarks/fps_samples.csv) (frame, fps; the
9,000-frame run).

#### Temperatures

RPCS3 v0.0.42-19984's performance overlay has no temperature readout, so there are none in
the screenshots. Windows exposes one ACPI thermal zone on this laptop; it read 81 °C for the
whole session without changing, so it does not track load and is not reported as a
measurement. The GPU is integrated and exposes no separate sensor to Windows. A tool with
direct sensor access (HWiNFO, for example) would be needed for real package temperatures.

### Screenshots

All are RPCS3 window captures during the runs above, with the overlay at the top left: FPS
and frame time, host CPU load per emulator thread group (PPU, SPU, RSX), guest RSX load, and
the frame rate and frame time graphs with their 1 % low, average, minimum and maximum.

#### Title screen (frame 1,170)

![Title screen with the RPCS3 performance overlay, 60 fps](benchmarks/01-title-screen.png)

#### Main menu (frame 1,260)

![Main menu: Local Game, Xbox LIVE Match, Achievements, 60 fps](benchmarks/02-main-menu.png)

#### Character select (frame 1,680)

![Character select with Charlie joined, 60 fps](benchmarks/03-character-select.png)

#### Opening level in hell (frame 2,863)

![Opening level with the controls sign and the first enemy, 59.95 fps](benchmarks/04-hell-tutorial.png)

#### Street, after the opening cutscene (frame 4,833)

![Street scene with the band and several characters on screen, 60 fps, 1 % low 45.9 fps](benchmarks/05-street-crowd.png)

#### First street level, the heaviest scene measured (frame 8,413)

![Street fight with zombies, 56.2 fps, frame time spikes to 56 ms in the graph](benchmarks/06-street-frame-drop.png)

### Caveats

* **Emulator, not hardware.** See the note at the top of this section. RPCS3's PPU recompiler and Vulkan
  backend run this build much faster per frame than its interpreter (20.8 to 49.9 fps in
  the interpreter run in [BOOT.md](BOOT.md#longer-runs)).
* **One laptop, one session.** A 15 W mobile CPU with integrated graphics and thermal
  limits; other development work was running on the PC at the same time. Scene C was
  measured once.
* **Game-side sampling.** The game's log averages over 30 frames, which hides single-frame
  hitches; the overlay graphs in the screenshots show them.
* **Silent audio.** The XNA layer's audio is silent ([BOOT.md](BOOT.md#gaps-and-next-steps)),
  so the cost of XMA decoding and mixing is not in these numbers.
* **The overlay is drawn by RPCS3** on the host, after the game's frame; it is not part of
  the PS3 output and costs a little host GPU time.

### Reproducing

1. Build and install the game: `.\ps3\build_game.ps1` ([BOOT.md](BOOT.md)).
2. Put the automation script above in `dev_hdd0\game\CMUR00001\USRDIR\cm_autotest.txt`.
3. Boot with the benchmark config:
   `rpcs3.exe --no-gui --config ps3\rpcs3-game-bench.yml <rpcs3>\dev_hdd0\game\CMUR00001\USRDIR\EBOOT.BIN`
   (or `.\ps3\build_game.ps1 -Stage run -Config ps3\rpcs3-game-bench.yml`).
4. Capture with `.\tools\capture_window.ps1 -Out shot.png` while it runs; the frame rate
   lines are in `USRDIR\cm_log.txt` and in RPCS3's `log\TTY.log`.
