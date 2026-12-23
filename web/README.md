# Charlie Murder in a web browser

The same C that cil2c makes for the PC and the PS3, compiled to WebAssembly with Emscripten, with WebGL 2 for the
picture and an AudioWorklet for the sound. It plays locally: a small server on 127.0.0.1 hands your browser the
module and the game's files.

**The build is not for hosting.** `charlie.wasm` contains the game's code and the server's `/title` its files. Keep
the output folder outside every repository (`build.py` refuses one inside) and never upload it.

## Build and play

Needed: Python 3, the .NET 9 SDK, Emscripten (tested with 7.0.5; `EMSDK_DIR` names the folder that holds `install/`
and `emscripten_config`), and the inputs of the PC build ([docs/BOOT.md](../docs/BOOT.md)): the carved `game.exe`, the
extracted package and the converted content.

```powershell
python web/build.py <game.exe> <build folder>
python web/serve.py <build folder> <extracted package> <converted content>
```

Then open http://127.0.0.1:8362/ in Edge or Chrome. The first visit loads about 170 MB before the first picture. The
page remembers which files those were and fetches them side by side on later visits.

| Pad | Key | Pad | Key |
| --- | --- | --- | --- |
| Start | Enter | Left stick | WASD |
| Back | Esc, Backspace | Right stick | IJKL |
| A, B, X, Y | Z or Space, X, C, V | D-pad (and left stick) | Arrows |
| LB, RB | Q, E | LT, RT | 1, 3 |

F or a double click is full screen. Gamepads work too, up to four; the keyboard plays as pad 1. Browsers start sound
only after a key or a click, so with a gamepad alone the page may ask for one.

Saves are kept by the browser (IndexedDB) for this address. Clearing the site's data deletes them.

`build.py --stage managed,c,wasm` picks stages, `--jobs` the parallel compiles, and `--quick` links in seconds without
the final optimiser, for development.

## How it works

| File | Part |
| --- | --- |
| `cmgfx_web.c` | the `cmgfx` graphics interface on WebGL 2. Draws go into a list; a frame's vertices are uploaded once. DXT textures go to the GPU as they are, so the browser must have S3TC |
| `cmaudio_web.c` | mixes with the shared `cmaudio.c` into a ring in shared memory |
| `charlie_web.c` | the frame call, statistics and pads; network play is stubbed out |
| `worker.js` | runs the game in a worker that owns the canvas, one call a display frame |
| `files.js` | the title folder as a read-only file system over HTTP; big sound banks are read in blocks, with read-ahead |
| `page.js`, `worklet.js` | keys, gamepads, and playing the ring |

- **The game's loop belongs to the browser.** `Game.Run` returns after starting up (`xna_host_loop`), and
  `Game.HostFrame` runs one turn of the loop.
- **Garbage is collected between frames.** WebAssembly hides local variables from the program, so the stack cannot be
  scanned. `cil_gc_collect` only makes a note, and `cil_gc_safepoint` collects when no managed code is running.
- **One thread.** The sound streams that have a thread of their own elsewhere are read by `cma_stream_poll`.
- **Exceptions** are setjmp/longjmp, on WebAssembly's own exception handling.

## Testing

`tests/play.js` runs the page in a headless Edge with its own profile, presses keys or a made-up gamepad's buttons, and
writes pictures, the log and frame times to a folder (which then holds game pictures: keep it out of repositories).

```powershell
node web/tests/play.js <output folder> --from 1200 --seconds 40 --shots 2,10,30 --keys "0.5:Enter;4:KeyZ;7:KeyZ;10:KeyZ;13:KeyZ"
```

The settings of [`xna_native.h`](../xna/native/xna_native.h) work in the address (`?CM_INPUT=...`) and with `--env`.
`CM_NOVSYNC=1` with `CM_LOCKSTEP=1` runs as fast as it can.

## Results

2026-12-23, i5-1235U with Intel integrated graphics, Edge and the desktop app's Chromium, other programs running.

| Scripted play at the display's 60 Hz | Average fps | Game's work a frame | Longest frames |
| --- | --- | --- | --- |
| Logos | 60.0 | 0.2 ms | 4 ms |
| Title, menus, character select | 57.1 | 2.3 ms | 681 ms (the level loads), 35 ms |
| Hell level and cutscene | 58.9 | 0.9 ms | 27 ms; in one second the browser asked for only 2 pictures |
| Street level, up to 178 draws | 60.0 | 1.1 ms | 15 ms |

- Without the display's limit the same input averaged about 380 fps over 24,800 frames, most of it on the street level.
  In that mode most seconds have a frame of 50 to 300 ms, probably the graphics queue; the limited runs do not.
- Sound: 127 s of that play mixed with 0 underruns.
- Checked by pictures: title, main menu, character select, hell level, street level. Keys and a made-up gamepad both
  play. Saves were there again after a restart of the browser.
- The PC build with the shared changes plays the same input; the 38 cil2c tests pass; the shared C files compile for
  the PS3 (not linked or run there).

## Not there

- Network play: Xbox LIVE Match cannot connect.
- Firefox and Safari have not been tried.
